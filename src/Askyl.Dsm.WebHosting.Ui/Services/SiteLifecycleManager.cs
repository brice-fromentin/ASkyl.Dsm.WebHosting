using System.ComponentModel;
using System.Diagnostics;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Data.Results;
using Askyl.Dsm.WebHosting.Globalization;
using Askyl.Dsm.WebHosting.Tools.Infrastructure;

namespace Askyl.Dsm.WebHosting.Ui.Services;

/// <summary>
/// Runs one site's process, one start, stop or disposal at a time under the site's lock. Disposal is fire-and-forget:
/// await StopAsync first when the process must actually be gone.
/// </summary>
public sealed partial class SiteLifecycleManager(
    ILogger<SiteLifecycleManager> logger,
    ILocalizer localizer,
    IProcessRunner processRunner,
    IAssemblyRuntimeDetector assemblyRuntimeDetector,
    WebSiteConfiguration configuration) : IDisposable, IAsyncDisposable
{
    #region Constants

    internal const string AspNetCoreUrlsEnvironmentVariable = "ASPNETCORE_URLS";

    internal const string AspNetCoreEnvironmentVariable = "ASPNETCORE_ENVIRONMENT";

    // .NET looks beside the running host before PATH: on the NAS, the package's runtimes/dotnet
    internal const string DotnetExecutable = "dotnet";

    private const int ProcessKillCleanupDelayMs = 500;

    private const int MillisecondsPerSecond = 1000;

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
    /// The site's configuration, replaced here by an edit that keeps this manager.
    /// </summary>
    public WebSiteConfiguration Configuration { get; set; } = configuration;

    /// <summary>
    /// Starts the site's process.
    /// </summary>
    public Task<ApiResult> StartAsync()
        => RunExclusiveAsync(nameof(StartAsync), LogCannotStartSiteDisposing, () => Task.FromResult(StartSite()));

    /// <summary>
    /// Stops the process gracefully, killing it after the timeout; succeeds if it is already stopped. A cancelled token
    /// ends the wait at once: the process is killed without waiting out the timeout.
    /// </summary>
    public Task<ApiResult> StopAsync(CancellationToken cancellationToken = default)
        => RunExclusiveAsync(nameof(StopAsync), LogCannotStopSiteDisposing, () => StopSiteAsync(cancellationToken));

    /// <summary>
    /// Gets the current runtime state, without the lock: a stop in progress never delays it.
    /// </summary>
    public WebSiteRuntimeState GetRuntimeState()
    {
        try
        {
            return new(!_isDisposing && _process?.HasExited == false);
        }
        catch (InvalidOperationException)
        {
            // Handle disposed between the read and the call (Process.HasExited then throws): its process had exited or been killed
            return new(false);
        }
    }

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

    private ApiResult StartSite()
    {
        if (_process?.HasExited == false)
        {
            LogSiteAlreadyRunning(Configuration.Name);
            return ApiResult.CreateFailure(localizer[LK.Error.SiteAlreadyRunning, Configuration.Name]);
        }

        DisposeStaleProcess();

        // Opened rather than File.Exists, which also answers false for a file that is there but unreadable
        try
        {
            File.OpenRead(Configuration.ApplicationRealPath).Dispose();
        }
        catch (UnauthorizedAccessException)
        {
            LogApplicationNotReadable(Configuration.Name, Configuration.ApplicationRealPath);
            return ApiResult.CreateFailure(localizer[LK.Error.ApplicationNotReadable, Configuration.ApplicationPath]);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException)
        {
            LogApplicationBinaryNotFound(Configuration.ApplicationRealPath);
            return ApiResult.CreateFailure(localizer[LK.Error.ApplicationBinaryNotFound, Configuration.ApplicationRealPath]);
        }

        var runtimeInfo = assemblyRuntimeDetector.Detect(Configuration.ApplicationRealPath);

        if (runtimeInfo is { IsCompatible: false })
        {
            // Only the result is localized: the log must stay greppable on a NAS set to any language
            LogSiteStartBlockedIncompatible(Configuration.Name, runtimeInfo.Channel);

            return ApiResult.CreateFailure(localizer[LK.Error.RuntimeNotInstalled, runtimeInfo.Channel]);
        }

        try
        {
            var startInfo = CreateProcessStartInfo();

            // The process's output readers run as long as the site: they must not keep the session and culture of the
            // administrator who started it, which the execution context carries
            using (ExecutionContext.SuppressFlow())
            {
                _process = processRunner.Start(startInfo);
            }

            LogSiteStarted(Configuration.Name, _process.Id);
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
        if (_process?.HasExited != false)
        {
            LogSiteAlreadyStopped(Configuration.Name);
            DisposeStaleProcess();
            return ApiResult.CreateSuccess();
        }

        // Disposed once stopped, or its pipes wait for the garbage collector
        using var processToStop = _process;
        _process = null;

        try
        {
            await StopProcessAsync(processToStop, cancellationToken);
            LogSiteStopped(Configuration.Name);
            return ApiResult.CreateSuccess();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or Win32Exception)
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

            DisposeStaleProcess();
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
                LogProcessWaitTimeout(Configuration.Name, process.Id, timeoutSeconds * MillisecondsPerSecond);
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

    private ProcessStartInfo CreateProcessStartInfo()
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = DotnetExecutable,
            // One argument whatever it holds: in Arguments, a space split the path and dotnet exited at once
            ArgumentList = { Configuration.ApplicationRealPath },
            WorkingDirectory = Path.GetDirectoryName(Configuration.ApplicationRealPath)!,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        startInfo.Environment[AspNetCoreUrlsEnvironmentVariable] = $"http://{WebSiteConstants.SiteHost}:{Configuration.InternalPort}";
        startInfo.Environment[AspNetCoreEnvironmentVariable] = Configuration.Environment;

        foreach (var envVar in Configuration.AdditionalEnvironmentVariables)
        {
            startInfo.Environment[envVar.Key] = envVar.Value;
        }

        return startInfo;
    }

    /// <summary>
    /// Disposes a stale process handle and clears the reference.
    /// </summary>
    private void DisposeStaleProcess()
    {
        _process?.Dispose();
        _process = null;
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
    /// Logs that the application binary was not found.
    /// </summary>
    [LoggerMessage(EventId = 1600004, Level = LogLevel.Error, Message = "Application binary not found: {ApplicationPath}")]
    private partial void LogApplicationBinaryNotFound(string applicationPath);

    /// <summary>
    /// Logs that site start was blocked due to incompatible framework.
    /// </summary>
    [LoggerMessage(EventId = 1600005, Level = LogLevel.Warning, Message = "Cannot start site '{SiteName}': it requires .NET {Channel}, which is not installed")]
    private partial void LogSiteStartBlockedIncompatible(string siteName, string channel);

    /// <summary>
    /// Logs successful site start with PID.
    /// </summary>
    [LoggerMessage(EventId = 1600006, Level = LogLevel.Information, Message = "Site '{SiteName}' started with PID {ProcessId}")]
    private partial void LogSiteStarted(string siteName, int processId);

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
    [LoggerMessage(EventId = 1600019, Level = LogLevel.Warning, Message = "Site '{SiteName}' process {ProcessId} did not exit within {TimeoutMs}ms")]
    private partial void LogProcessWaitTimeout(string siteName, int processId, long timeoutMs);

    /// <summary>
    /// Logs an unexpected failure of a lifecycle operation, returned to its caller as a failure.
    /// </summary>
    [LoggerMessage(EventId = 1600020, Level = LogLevel.Error, Message = "Lifecycle command '{CommandName}' failed unexpectedly for site '{SiteName}'")]
    private partial void LogLifecycleCommandFailed(Exception ex, string commandName, string siteName);

    /// <summary>
    /// Logs a site that cannot start because this process, which it would run as, may not read its application.
    /// </summary>
    [LoggerMessage(EventId = 1600021, Level = LogLevel.Error, Message = "Cannot start site '{SiteName}': {ApplicationPath} exists but cannot be read; DSM's http group has no access to it")]
    private partial void LogApplicationNotReadable(string siteName, string applicationPath);

    // 1600022 (LifecycleCommandNotQueued) was removed in 0.8.7: never reuse it, compare-logs.sh matches events across builds

    #endregion
}
