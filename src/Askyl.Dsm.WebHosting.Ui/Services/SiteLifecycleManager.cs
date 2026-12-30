using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Ui.Data.Results;
using Askyl.Dsm.WebHosting.Ui.Globalization;
using Askyl.Dsm.WebHosting.Ui.Tools.Infrastructure;

namespace Askyl.Dsm.WebHosting.Ui.Services;

/// <summary>
/// Decides when one site runs, through its keeper: one start, stop or disposal at a time under the site's lock, and a
/// restart when it exits on its own. The keeper runs as the site's account; only DSM can bring one, on an
/// administrator's demand or when the NAS starts. Disposal is fire-and-forget: await StopAsync first when the process must actually be gone.
/// </summary>
public sealed partial class SiteLifecycleManager(
    ILogger<SiteLifecycleManager> logger,
    ILocalizer localizer,
    ISiteKeepers keepers,
    IAssemblyRuntimeDetector assemblyRuntimeDetector,
    TimeProvider timeProvider,
    WebSiteConfiguration configuration) : IDisposable, IAsyncDisposable
{
    #region Constants

    /// <summary>
    /// The package's own runtime, as its link reaches it.
    /// </summary>
    internal const string DotnetExecutable = ApplicationConstants.PackageDirectory + "/target/runtimes/dotnet";

    /// <summary>
    /// How long a keeper DSM has just been asked for may take to arrive: well under a second on the Virtual DSM, longer on
    /// a busy NAS.
    /// </summary>
    private const int KeeperArrivalTimeoutSeconds = 30;

    private const int KeeperArrivalPollMilliseconds = 20;

    /// <summary>
    /// How long DSM may take to start a site's keeper after the package, both starting with the NAS.
    /// </summary>
    internal const int KeeperExpectedWithinSeconds = 120;

    private const int ProcessKillCleanupDelayMs = 500;

    private const int MillisecondsPerSecond = 1000;

    /// <summary>
    /// Automatic restarts of a site whose process exits on its own, within <see cref="AutomaticRestartWindowMinutes"/>:
    /// past them, the site is left stopped.
    /// </summary>
    internal const int MaxAutomaticRestarts = 3;

    internal const int AutomaticRestartWindowMinutes = 10;

    /// <summary>
    /// The wait before each automatic restart, so a site that dies at once does not spin.
    /// </summary>
    internal const int AutomaticRestartDelaySeconds = 5;

    #endregion

    /// <summary>
    /// Never disposed: it holds no handle, and a call that loses the race with disposal must get the refusal, not an
    /// ObjectDisposedException.
    /// </summary>
    private readonly SemaphoreSlim _lock = new(1, 1);

    /// <summary>
    /// Written under the lock, read without it by <see cref="GetRuntimeState"/>.
    /// </summary>
    private volatile IProcessHandle? _process;

    /// <summary>
    /// Disposal asked for: every later call is refused.
    /// </summary>
    private volatile bool _isDisposing;

    /// <summary>
    /// Disposal done, under the lock: a call that waited behind it is refused rather than start a process nothing owns.
    /// </summary>
    private bool _isDisposed;

    /// <summary>
    /// When each automatic restart still in the window was decided, as timestamps; under the lock. A requested start
    /// that succeeds clears it.
    /// </summary>
    private readonly Queue<long> _automaticRestarts = new();

    /// <summary>
    /// The automatic restart waiting out its delay, under the lock: a requested start or stop clears it, and the restart
    /// runs only if it is still the one pending.
    /// </summary>
    private object? _pendingRestart;

    /// <summary>
    /// The site is to start as soon as its keeper arrives; under the lock.
    /// </summary>
    private bool _startWhenReady;

    /// <summary>
    /// The way to the site's keeper, opened under the lock.
    /// </summary>
    private ISiteKeeper? _keeper;

    /// <summary>
    /// The site's configuration, replaced here by an edit that keeps this manager.
    /// </summary>
    public WebSiteConfiguration Configuration { get; set; } = configuration;

    /// <summary>
    /// Listens for the site's keeper: one that arrives for a site that is not to run is sent away.
    /// </summary>
    public Task<ApiResult> ConnectAsync()
        => RunExclusiveAsync(nameof(ConnectAsync), LogCannotStartSiteDisposing, () =>
        {
            var keeper = OpenKeeper();

            // It may have been waiting, and have reported before anyone listened
            if (keeper.IsReady)
            {
                _ = OnKeeperReadyAsync(keeper);
            }

            return Task.FromResult(ApiResult.CreateSuccess());
        });

    /// <summary>
    /// Starts the site's process, as asked for: once started, its automatic restarts count from none again.
    /// </summary>
    /// <param name="launch">
    /// Asks DSM for the site's keeper, which takes an administrator's session. Without it the site starts once its keeper
    /// arrives, which counts as a success.
    /// </param>
    public Task<ApiResult> StartAsync(Func<Task<ApiResult>>? launch = null)
        => RunExclusiveAsync(nameof(StartAsync), LogCannotStartSiteDisposing, () => StartRequestedSiteAsync(launch));

    /// <summary>
    /// Stops the process gracefully, killing it after the timeout; succeeds if it is already stopped. A cancelled token
    /// ends the wait at once: the process is killed without waiting out the timeout.
    /// </summary>
    /// <param name="keepKeeper">Leaves the keeper waiting, for a site that is to start again without a session.</param>
    /// <param name="cancellationToken">Cuts the wait short.</param>
    public Task<ApiResult> StopAsync(bool keepKeeper = false, CancellationToken cancellationToken = default)
        => RunExclusiveAsync(nameof(StopAsync), LogCannotStopSiteDisposing, async () =>
        {
            var result = await StopSiteAsync(cancellationToken);

            if (!keepKeeper)
            {
                DismissKeeper();
            }

            return result;
        });

    /// <summary>
    /// Gets the current runtime state, without the lock: a stop in progress never delays it.
    /// </summary>
    public WebSiteRuntimeState GetRuntimeState() => new(!_isDisposing && _process?.HasExited == false);

    /// <summary>
    /// Refuses every later call and returns; the process is killed in the background once the operations already
    /// holding or awaiting the lock are done.
    /// </summary>
    public void Dispose() => _ = DisposeAsync();

    /// <summary>
    /// Refuses every later call, and ends once the operations already holding or awaiting the lock are done and the
    /// process is killed: a successor may then take its port.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        _isDisposing = true;
        await DisposeUnderLockAsync();
    }

    #region Operations

    /// <summary>
    /// Runs one operation under the site's lock; an unexpected fault becomes a failure for its caller.
    /// </summary>
    private async Task<ApiResult> RunExclusiveAsync(string operationName, Action<string> logRefusal, Func<Task<ApiResult>> operation)
    {
        if (_isDisposing)
        {
            return Refuse(logRefusal);
        }

        await _lock.WaitAsync();

        try
        {
            return _isDisposed ? Refuse(logRefusal) : await operation();
        }
        catch (Exception ex)
        {
            LogLifecycleCommandFailed(ex, operationName, Configuration.Name);
            return ApiResult.CreateFailure(localizer[LK.Error.OperationFailed]);
        }
        finally
        {
            _lock.Release();
        }
    }

    private ApiResult Refuse(Action<string> logRefusal)
    {
        logRefusal(Configuration.Name);
        return ApiResult.CreateFailure(localizer[LK.Error.SiteConfigUpdating]);
    }

    /// <summary>
    /// A start the administrator asked for, never an automatic restart: one that starts the site clears the restart
    /// history, so its next unexpected exit is restarted again.
    /// </summary>
    private async Task<ApiResult> StartRequestedSiteAsync(Func<Task<ApiResult>>? launch)
    {
        var result = await StartSiteAsync(launch);

        if (result.Success)
        {
            _automaticRestarts.Clear();
        }

        return result;
    }

    private async Task<ApiResult> StartSiteAsync(Func<Task<ApiResult>>? launch)
    {
        _pendingRestart = null;
        _startWhenReady = false;

        if (_process?.HasExited == false)
        {
            LogSiteAlreadyRunning(Configuration.Name);
            return ApiResult.CreateFailure(localizer[LK.Error.SiteAlreadyRunning, Configuration.Name]);
        }

        _process = null;

        // Whatever comes next: a keeper that finds nobody listening waits for ever
        OpenKeeper();
        var result = await StartStoppedSiteAsync(launch);

        if (!result.Success)
        {
            DismissKeeper();
        }

        return result;
    }

    private async Task<ApiResult> StartStoppedSiteAsync(Func<Task<ApiResult>>? launch)
    {
        // A local run: the paths are the NAS's, and no account could run the site
        if (!keepers.IsAvailable)
        {
            LogNotOnDsm(Configuration.Name);
            return ApiResult.CreateFailure(localizer[LK.Error.SiteAccountFailed]);
        }

        // Opened rather than File.Exists, which also answers false for a file that is there but unreadable
        try
        {
            await SiteFile.CheckReadableAsync(Configuration.ApplicationRealPath);
        }
        catch (UnauthorizedAccessException)
        {
            LogApplicationNotReadable(Configuration.Name, Configuration.ApplicationRealPath);
            return ApiResult.CreateFailure(localizer[LK.Error.ApplicationNotReadable, Configuration.ApplicationPath]);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException)
        {
            LogApplicationBinaryNotFound(ex, Configuration.ApplicationRealPath);
            return ApiResult.CreateFailure(localizer[LK.Error.ApplicationBinaryNotFound, Configuration.ApplicationRealPath]);
        }

        var runtimeInfo = assemblyRuntimeDetector.Detect(Configuration.ApplicationRealPath, Configuration.AdditionalEnvironmentVariables);

        if (runtimeInfo is { IsCompatible: false })
        {
            // Only the result is localized: the log must stay greppable on a NAS set to any language
            LogSiteStartBlockedIncompatible(Configuration.Name, runtimeInfo.Channel);

            return ApiResult.CreateFailure(localizer[LK.Error.RuntimeNotInstalled, runtimeInfo.Channel]);
        }

        var keeper = OpenKeeper();

        if (!keeper.IsReady)
        {
            if (launch is null)
            {
                _startWhenReady = true;
                LogWaitingForKeeper(Configuration.Name);
                _ = WarnIfStillWaitingAsync();

                return ApiResult.CreateSuccess();
            }

            var launched = await LaunchKeeperAsync(launch);

            if (!launched.Success)
            {
                return launched;
            }

            keeper = OpenKeeper();
        }

        try
        {
            var started = keeper.Start(CreateCommand());
            _process = started;

            // What watches the exit runs as long as the site: it must not keep the session and culture of the
            // administrator who started it, which the execution context carries
            using (ExecutionContext.SuppressFlow())
            {
                _ = RestartAfterExitAsync(started);
            }

            LogSiteStarted(Configuration.Name);
            return ApiResult.CreateSuccess();
        }
        catch (Exception ex)
        {
            LogFailedToStartSite(ex, Configuration.Name);
            return ApiResult.CreateFailure(localizer[LK.Error.OperationFailed]);
        }
    }

    private async Task<ApiResult> StopSiteAsync(CancellationToken cancellationToken)
    {
        _pendingRestart = null;
        _startWhenReady = false;

        if (_process?.HasExited != false)
        {
            LogSiteAlreadyStopped(Configuration.Name);
            _process = null;
            return ApiResult.CreateSuccess();
        }

        var processToStop = _process;
        _process = null;

        try
        {
            await StopProcessAsync(processToStop, cancellationToken);
            LogSiteStopped(Configuration.Name);
            return ApiResult.CreateSuccess();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            LogSiteProcessNotFound(ex, Configuration.Name);
            return ApiResult.CreateSuccess();
        }
        catch (Exception ex)
        {
            LogFailedToStopSite(ex, Configuration.Name);
            return ApiResult.CreateFailure(localizer[LK.Error.OperationFailed]);
        }
    }

    /// <summary>
    /// Kills the process once the operations ahead of it are done; a second disposal finds nothing left to do.
    /// </summary>
    private async Task DisposeUnderLockAsync()
    {
        await _lock.WaitAsync().ConfigureAwait(false);

        try
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            LogDisposingLifecycleManager(Configuration.Name);

            if (_process?.HasExited == false)
            {
                LogForceKillingProcessOnDispose(Configuration.Name);

                try
                {
                    _process.Kill();
                    await Task.Delay(ProcessKillCleanupDelayMs).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    LogFailedToKillProcessOnDispose(ex, Configuration.Name);
                }
            }

            _process = null;
            _keeper?.Dispose();
        }
        catch (Exception ex)
        {
            // Nothing awaits disposal: a fault would go unobserved
            LogLifecycleCommandFailed(ex, nameof(Dispose), Configuration.Name);
        }
        finally
        {
            _lock.Release();
        }
    }

    #endregion

    #region Automatic Restart

    /// <summary>
    /// Waits for the process to exit: an exit nobody asked for is logged with its code, then an enabled site restarts after
    /// a delay, at most <see cref="MaxAutomaticRestarts"/> times within the window. A requested stop clears the process
    /// before signalling it, and disposal is flagged before its kill: their exits restart nothing.
    /// </summary>
    private async Task RestartAfterExitAsync(IProcessHandle process)
    {
        try
        {
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);

            if (_isDisposing)
            {
                return;
            }

            object? restart;

            await _lock.WaitAsync().ConfigureAwait(false);

            try
            {
                // Not the current process: a requested stop, or a start that found it exited, came first
                restart = _isDisposed || _process != process ? null : ScheduleRestartAfterExit(process);
            }
            finally
            {
                _lock.Release();
            }

            if (restart is null)
            {
                return;
            }

            await Task.Delay(TimeSpan.FromSeconds(AutomaticRestartDelaySeconds), timeProvider).ConfigureAwait(false);
            await _lock.WaitAsync().ConfigureAwait(false);

            try
            {
                // A requested start, stop or disposal during the wait came first
                if (_isDisposed || _pendingRestart != restart)
                {
                    return;
                }

                // An edit may have disabled the site
                if (Configuration.IsEnabled)
                {
                    await StartSiteAsync(launch: null);
                }
                else
                {
                    _pendingRestart = null;
                    DismissKeeper();
                }
            }
            finally
            {
                _lock.Release();
            }
        }
        catch (Exception ex)
        {
            // Nothing awaits this: a fault would go unobserved
            LogLifecycleCommandFailed(ex, nameof(RestartAfterExitAsync), Configuration.Name);
        }
    }

    /// <summary>
    /// Logs an exit nobody asked for and forgets its process, then schedules the restart its window allows; returns the
    /// pending restart, or null when the site stays stopped. Under the lock.
    /// </summary>
    private object? ScheduleRestartAfterExit(IProcessHandle process)
    {
        LogSiteExitedUnexpectedly(Configuration.Name, process.ExitCode);
        _process = null;

        if (!Configuration.IsEnabled)
        {
            DismissKeeper();
            return null;
        }

        if (!TryCountRestart())
        {
            return null;
        }

        LogSiteRestarting(Configuration.Name, AutomaticRestartDelaySeconds, _automaticRestarts.Count, MaxAutomaticRestarts);

        return _pendingRestart = new();
    }

    /// <summary>
    /// Counts one more automatic restart; false when the window allows none, and the site is left stopped. Under the lock.
    /// </summary>
    private bool TryCountRestart()
    {
        while (_automaticRestarts.TryPeek(out var decidedAt) && timeProvider.GetElapsedTime(decidedAt) >= TimeSpan.FromMinutes(AutomaticRestartWindowMinutes))
        {
            _ = _automaticRestarts.Dequeue();
        }

        if (_automaticRestarts.Count >= MaxAutomaticRestarts)
        {
            LogSiteLeftStopped(Configuration.Name, MaxAutomaticRestarts, AutomaticRestartWindowMinutes);
            DismissKeeper();
            return false;
        }

        _automaticRestarts.Enqueue(timeProvider.GetTimestamp());
        return true;
    }

    #endregion

    #region Keeper

    /// <summary>
    /// The way to the site's keeper, opened once. Under the lock.
    /// </summary>
    private ISiteKeeper OpenKeeper()
    {
        if (_keeper is null)
        {
            var keeper = keepers.Open(Configuration.Account);
            keeper.Ready += (_, _) => _ = OnKeeperReadyAsync(keeper);
            _keeper = keeper;
        }

        return _keeper;
    }

    /// <summary>
    /// Has DSM bring the keeper, and waits for it: DSM answers success whatever becomes of the task.
    /// </summary>
    private async Task<ApiResult> LaunchKeeperAsync(Func<Task<ApiResult>> launch)
    {
        // The site's folder may have been made again since they were opened: a keeper waits at the pipes of today's
        _keeper?.Dispose();
        _keeper = null;
        var keeper = OpenKeeper();
        var launched = await launch();
        var asked = timeProvider.GetTimestamp();

        while (launched.Success && !keeper.IsReady && timeProvider.GetElapsedTime(asked) < TimeSpan.FromSeconds(KeeperArrivalTimeoutSeconds))
        {
            await Task.Delay(KeeperArrivalPollMilliseconds);
        }

        // One that was waiting for the package reports now, whatever DSM answered
        if (keeper.IsReady)
        {
            return ApiResult.CreateSuccess();
        }

        if (!launched.Success)
        {
            return launched;
        }

        LogKeeperMissing(Configuration.Name, KeeperArrivalTimeoutSeconds);
        return ApiResult.CreateFailure(localizer[LK.Error.SiteAccountFailed]);
    }

    /// <summary>
    /// A keeper arrived: its site starts if it was waiting for it, and it is sent away when the site is not to run. One
    /// brought by a start in progress finds the site running once the lock is free; one that took the place of a running
    /// site's keeper is there for the restart that follows.
    /// </summary>
    private async Task OnKeeperReadyAsync(ISiteKeeper keeper)
    {
        await RunExclusiveAsync(nameof(OnKeeperReadyAsync), LogCannotStartSiteDisposing, async () =>
        {
            if (keeper != _keeper || _process is not null || _pendingRestart is not null)
            {
                return ApiResult.CreateSuccess();
            }

            if (_startWhenReady && Configuration.IsEnabled)
            {
                var started = await StartSiteAsync(launch: null);

                // Still waiting: the keeper was gone again. The site's code can announce such ones without end
                if (_startWhenReady)
                {
                    _startWhenReady = TryCountRestart();
                }

                return started;
            }

            DismissKeeper();
            return ApiResult.CreateSuccess();
        });
    }

    private void DismissKeeper()
    {
        if (_keeper is { IsReady: true })
        {
            _keeper.Dismiss();
        }
    }

    /// <summary>
    /// DSM's task may have been deleted or disabled: nobody would know why the site stays stopped.
    /// </summary>
    private async Task WarnIfStillWaitingAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(KeeperExpectedWithinSeconds), timeProvider).ConfigureAwait(false);

        if (_startWhenReady && !_isDisposing)
        {
            LogKeeperNeverCame(Configuration.Name, KeeperExpectedWithinSeconds);
        }
    }

    #endregion

    #region Process Management

    /// <summary>
    /// Stops the process with graceful shutdown and timeout-based force kill.
    /// </summary>
    private async Task StopProcessAsync(IProcessHandle? process, CancellationToken cancellationToken)
    {
        if (process?.HasExited != false)
        {
            LogProcessAlreadyDead(Configuration.Name);
            return;
        }

        process.SendGracefulShutdownSignal();

        int timeoutSeconds = Configuration.ProcessTimeoutSeconds;
        LogSentSigTerm(Configuration.Name, timeoutSeconds);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeoutSeconds * MillisecondsPerSecond);

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                LogProcessWaitTimeout(Configuration.Name, timeoutSeconds * MillisecondsPerSecond);
                await ForceKillProcessAsync(process);
            }
        }
    }

    private async Task ForceKillProcessAsync(IProcessHandle process)
    {
        LogDidNotStopGracefully(Configuration.Name);

        try
        {
            process.Kill();
            // Not the caller's token: a cancelled stop still kills, and cutting this short would report the kill as failed
            await Task.Delay(ProcessKillCleanupDelayMs);
        }
        catch (Exception killEx)
        {
            LogFailedToForceKill(killEx, Configuration.Name);
        }
    }

    private SiteCommand CreateCommand()
    {
        Dictionary<string, string> environment = [];

        // A shell cannot export a name holding ":", and passing it another way shows its value in a command line, to every
        // account of the NAS. .NET's configuration reads both spellings as one
        foreach (var (name, value) in Configuration.AdditionalEnvironmentVariables)
        {
            environment[name.Replace(WebSiteConstants.ConfigurationLevelSeparator, WebSiteConstants.EnvironmentLevelSeparator, StringComparison.Ordinal)] = value;
        }

        environment[WebSiteConstants.AspNetCoreUrlsVariable] = $"http://{WebSiteConstants.SiteHost}:{Configuration.InternalPort}";
        environment[WebSiteConstants.AspNetCoreEnvironmentVariable] = Configuration.Environment;

        return new(DotnetExecutable, Configuration.ApplicationRealPath, Path.GetDirectoryName(Configuration.ApplicationRealPath)!, environment);
    }

    #endregion

    #region Logging

    /// <summary>
    /// Logs failure to start site due to disposal.
    /// </summary>
    [LoggerMessage(EventId = 1600001, Level = LogLevel.Warning, Message = "Cannot start site '{SiteName}': lifecycle manager is disposing")]
    private partial void LogCannotStartSiteDisposing(string siteName);

    /// <summary>
    /// Logs failure to stop site due to disposal.
    /// </summary>
    [LoggerMessage(EventId = 1600002, Level = LogLevel.Warning, Message = "Cannot stop site '{SiteName}': lifecycle manager is disposing")]
    private partial void LogCannotStopSiteDisposing(string siteName);

    /// <summary>
    /// Logs that a site is already running.
    /// </summary>
    [LoggerMessage(EventId = 1600003, Level = LogLevel.Warning, Message = "Site '{SiteName}' is already running")]
    private partial void LogSiteAlreadyRunning(string siteName);

    /// <summary>
    /// Logs that the application binary was not found, or could not be opened in time.
    /// </summary>
    [LoggerMessage(EventId = 1600004, Level = LogLevel.Error, Message = "Application binary not found: {ApplicationPath}")]
    private partial void LogApplicationBinaryNotFound(Exception ex, string applicationPath);

    /// <summary>
    /// Logs that site start was blocked due to incompatible framework.
    /// </summary>
    [LoggerMessage(EventId = 1600005, Level = LogLevel.Warning, Message = "Cannot start site '{SiteName}': it requires .NET {Channel}, which is not installed")]
    private partial void LogSiteStartBlockedIncompatible(string siteName, string channel);

    /// <summary>
    /// Logs successful site start.
    /// </summary>
    [LoggerMessage(EventId = 1600006, Level = LogLevel.Information, Message = "Site '{SiteName}' started")]
    private partial void LogSiteStarted(string siteName);

    /// <summary>
    /// Logs failure to start site.
    /// </summary>
    [LoggerMessage(EventId = 1600007, Level = LogLevel.Error, Message = "Failed to start site: {SiteName}")]
    private partial void LogFailedToStartSite(Exception ex, string siteName);

    /// <summary>
    /// Logs that a site is already stopped (idempotent operation).
    /// </summary>
    [LoggerMessage(EventId = 1600008, Level = LogLevel.Warning, Message = "Site '{SiteName}' is already stopped (idempotent operation)")]
    private partial void LogSiteAlreadyStopped(string siteName);

    /// <summary>
    /// Logs successful site stop.
    /// </summary>
    [LoggerMessage(EventId = 1600009, Level = LogLevel.Information, Message = "Site '{SiteName}' stopped successfully")]
    private partial void LogSiteStopped(string siteName);

    /// <summary>
    /// Logs that the site process no longer exists.
    /// </summary>
    [LoggerMessage(EventId = 1600010, Level = LogLevel.Warning, Message = "Site '{SiteName}' process no longer exists.")]
    private partial void LogSiteProcessNotFound(Exception ex, string siteName);

    /// <summary>
    /// Logs failure to stop site.
    /// </summary>
    [LoggerMessage(EventId = 1600011, Level = LogLevel.Error, Message = "Failed to stop site: {SiteName}")]
    private partial void LogFailedToStopSite(Exception ex, string siteName);

    /// <summary>
    /// Logs disposal of the lifecycle manager.
    /// </summary>
    [LoggerMessage(EventId = 1600012, Level = LogLevel.Information, Message = "Disposing lifecycle manager for site '{SiteName}'")]
    private partial void LogDisposingLifecycleManager(string siteName);

    /// <summary>
    /// Logs force kill of process during dispose.
    /// </summary>
    [LoggerMessage(EventId = 1600013, Level = LogLevel.Warning, Message = "Force killing process during dispose for site '{SiteName}'")]
    private partial void LogForceKillingProcessOnDispose(string siteName);

    /// <summary>
    /// Logs failure to kill process during dispose.
    /// </summary>
    [LoggerMessage(EventId = 1600014, Level = LogLevel.Error, Message = "Failed to kill process during dispose for site '{SiteName}'")]
    private partial void LogFailedToKillProcessOnDispose(Exception ex, string siteName);

    /// <summary>
    /// Logs that the site process was already dead during cleanup.
    /// </summary>
    [LoggerMessage(EventId = 1600015, Level = LogLevel.Warning, Message = "Site '{SiteName}' process was already dead. Cleaning up state.")]
    private partial void LogProcessAlreadyDead(string siteName);

    /// <summary>
    /// Logs sending SIGTERM signal to the site process.
    /// </summary>
    [LoggerMessage(EventId = 1600016, Level = LogLevel.Information, Message = "Site '{SiteName}' sent SIGTERM (timeout {Timeout}s)")]
    private partial void LogSentSigTerm(string siteName, int timeout);

    /// <summary>
    /// Logs failure to stop gracefully, triggering force kill.
    /// </summary>
    [LoggerMessage(EventId = 1600017, Level = LogLevel.Warning, Message = "Site '{SiteName}' did not stop gracefully. Force killing process.")]
    private partial void LogDidNotStopGracefully(string siteName);

    /// <summary>
    /// Logs failure to force kill the process.
    /// </summary>
    [LoggerMessage(EventId = 1600018, Level = LogLevel.Error, Message = "Failed to force kill process for site '{SiteName}'. Process may still be running.")]
    private partial void LogFailedToForceKill(Exception ex, string siteName);

    /// <summary>
    /// Logs that a process did not exit within the specified timeout.
    /// </summary>
    [LoggerMessage(EventId = 1600019, Level = LogLevel.Warning, Message = "Site '{SiteName}' did not exit within {TimeoutMs}ms")]
    private partial void LogProcessWaitTimeout(string siteName, long timeoutMs);

    /// <summary>
    /// Logs an unexpected failure of a lifecycle operation, returned to its caller as a failure.
    /// </summary>
    [LoggerMessage(EventId = 1600020, Level = LogLevel.Error, Message = "Lifecycle command '{CommandName}' failed unexpectedly for site '{SiteName}'")]
    private partial void LogLifecycleCommandFailed(Exception ex, string commandName, string siteName);

    /// <summary>
    /// Logs a site that cannot start because the package's account may not read its application.
    /// </summary>
    [LoggerMessage(EventId = 1600021, Level = LogLevel.Error, Message = "Cannot start site '{SiteName}': {ApplicationPath} exists but cannot be read; the package's account has no access to it")]
    private partial void LogApplicationNotReadable(string siteName, string applicationPath);

    // 1600022 (LifecycleCommandNotQueued) was removed in 0.9.0: never reuse it, compare-logs.sh matches events across builds

    /// <summary>
    /// Logs a site's process that exited without a requested stop, with its exit code.
    /// </summary>
    [LoggerMessage(EventId = 1600023, Level = LogLevel.Warning, Message = "Site '{SiteName}' exited unexpectedly with code {ExitCode}")]
    private partial void LogSiteExitedUnexpectedly(string siteName, int exitCode);

    /// <summary>
    /// Logs an automatic restart scheduled after an unexpected exit.
    /// </summary>
    [LoggerMessage(EventId = 1600024, Level = LogLevel.Information, Message = "Site '{SiteName}' restarts in {DelaySeconds}s: automatic restart {Restart} of {MaxRestarts}")]
    private partial void LogSiteRestarting(string siteName, int delaySeconds, int restart, int maxRestarts);

    /// <summary>
    /// Logs a site left stopped because it used up its automatic restarts.
    /// </summary>
    [LoggerMessage(EventId = 1600025, Level = LogLevel.Warning, Message = "Site '{SiteName}' is left stopped: it exited again after {MaxRestarts} automatic restarts within {WindowMinutes} minutes")]
    private partial void LogSiteLeftStopped(string siteName, int maxRestarts, int windowMinutes);

    /// <summary>
    /// Logs a site that starts once DSM has brought its keeper.
    /// </summary>
    [LoggerMessage(EventId = 1600026, Level = LogLevel.Information, Message = "Site '{SiteName}' starts as soon as DSM brings its keeper")]
    private partial void LogWaitingForKeeper(string siteName);

    /// <summary>
    /// Logs a site still stopped because DSM never ran the task: deleted or disabled in DSM, usually.
    /// </summary>
    [LoggerMessage(EventId = 1600027, Level = LogLevel.Warning, Message = "Site '{SiteName}' is still stopped: DSM did not bring its keeper within {Seconds}s. Starting it from the interface says whether DSM still has the task")]
    private partial void LogKeeperNeverCame(string siteName, int seconds);

    /// <summary>
    /// Logs a task DSM said it ran, but that brought no keeper.
    /// </summary>
    [LoggerMessage(EventId = 1600028, Level = LogLevel.Warning, Message = "DSM ran its task for site '{SiteName}', but no keeper came within {Seconds}s")]
    private partial void LogKeeperMissing(string siteName, int seconds);

    /// <summary>
    /// Logs a site that cannot start outside DSM: a local run.
    /// </summary>
    [LoggerMessage(EventId = 1600029, Level = LogLevel.Information, Message = "Site '{SiteName}' does not start: this is not a NAS")]
    private partial void LogNotOnDsm(string siteName);

    #endregion
}
