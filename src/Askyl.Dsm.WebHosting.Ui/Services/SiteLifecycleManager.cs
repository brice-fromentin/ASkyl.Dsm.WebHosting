using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Channels;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Data.Results;
using Askyl.Dsm.WebHosting.Globalization;
using Askyl.Dsm.WebHosting.Tools.Infrastructure;

namespace Askyl.Dsm.WebHosting.Ui.Services;

/// <summary>
/// Runs one site's process, serializing every operation through a command channel. Disposal is fire-and-forget:
/// await StopAsync first when the process must actually be gone.
/// </summary>
public sealed class SiteLifecycleManager(
    ILogger<SiteLifecycleManager> logger,
    ILocalizer localizer,
    IProcessRunner processRunner,
    IAssemblyRuntimeDetector assemblyRuntimeDetector,
    WebSiteConfiguration configuration) : IDisposable
{
    internal const string AspNetCoreUrlsEnvironmentVariable = "ASPNETCORE_URLS";

    internal const string AspNetCoreEnvironmentVariable = "ASPNETCORE_ENVIRONMENT";

    internal const string DotnetExecutable = "dotnet";

    /// <summary>
    /// Lifecycle commands queued per site.
    /// </summary>
    private const int CommandChannelCapacity = 16;

    private const int ProcessKillCleanupDelayMs = 500;

    private const int MillisecondsPerSecond = 1000;

    private readonly Channel<LifecycleCommand> _channel = Channel.CreateBounded<LifecycleCommand>(new BoundedChannelOptions(CommandChannelCapacity)
    {
        FullMode = BoundedChannelFullMode.Wait,
        SingleReader = true,
        SingleWriter = false
    });
    private readonly Lock _commandLoopLock = new();
    private volatile Task? _commandLoop;
    private IProcessHandle? _process;
    private volatile bool _isDisposing;

    /// <summary>
    /// The site's configuration, replaced here by an edit that keeps this manager.
    /// </summary>
    public WebSiteConfiguration Configuration { get; set; } = configuration;

    /// <summary>
    /// Starts the site's process.
    /// </summary>
    public async Task<ApiResult> StartAsync()
    {
        if (_isDisposing)
        {
            logger.CannotStartSiteDisposing(Configuration.Name);
            return ApiResult.CreateFailure(localizer[LK.Error.SiteConfigUpdating]);
        }

        EnsureLoopStarted();
        var tcs = new TaskCompletionSource<ApiResult>(TaskCreationOptions.RunContinuationsAsynchronously);

        if (!_channel.Writer.TryWrite(new StartCommand(tcs)))
        {
            logger.LifecycleCommandNotQueued(nameof(StartCommand), Configuration.Name);
            return ApiResult.CreateFailure(localizer[LK.Error.FailedToQueueStart]);
        }

        return await tcs.Task;
    }

    /// <summary>
    /// Stops the process gracefully, killing it after the timeout; succeeds if it is already stopped.
    /// </summary>
    public async Task<ApiResult> StopAsync(CancellationToken cancellationToken = default)
    {
        if (_isDisposing)
        {
            logger.CannotStopSiteDisposing(Configuration.Name);
            return ApiResult.CreateFailure(localizer[LK.Error.SiteConfigUpdating]);
        }

        EnsureLoopStarted();
        var tcs = new TaskCompletionSource<ApiResult>(TaskCreationOptions.RunContinuationsAsynchronously);

        if (!_channel.Writer.TryWrite(new StopCommand(tcs, cancellationToken)))
        {
            logger.LifecycleCommandNotQueued(nameof(StopCommand), Configuration.Name);
            return ApiResult.CreateFailure(localizer[LK.Error.FailedToQueueStop]);
        }

        return await tcs.Task;
    }

    /// <summary>
    /// Gets the current runtime state of this instance.
    /// </summary>
    public async Task<WebSiteRuntimeState> GetRuntimeStateAsync(CancellationToken cancellationToken = default)
    {
        if (_isDisposing)
        {
            return new WebSiteRuntimeState(false);
        }

        EnsureLoopStarted();
        var tcs = new TaskCompletionSource<WebSiteRuntimeState>(TaskCreationOptions.RunContinuationsAsynchronously);

        if (!_channel.Writer.TryWrite(new GetStateCommand(tcs)))
        {
            return new WebSiteRuntimeState(false);
        }

        return await tcs.Task.WaitAsync(cancellationToken);
    }

    /// <summary>
    /// Queues disposal and returns; the loop drains pending commands, then kills the process in the background.
    /// </summary>
    public void Dispose()
    {
        if (_isDisposing)
        {
            return;
        }

        _isDisposing = true;

        // Runs after every command already queued
        _ = _channel.Writer.TryWrite(new DisposeCommand());
        _channel.Writer.Complete();
    }

    #region Command Loop

    /// <summary>
    /// Starts the consumer loop once: the lock keeps the channel's SingleReader contract under concurrent callers.
    /// </summary>
    private void EnsureLoopStarted()
    {
        if (_commandLoop is not null)
        {
            return;
        }

        var culture = CultureInfo.CurrentCulture;
        var uiCulture = CultureInfo.CurrentUICulture;

        lock (_commandLoopLock)
        {
            // The loop outlives the flow that started it and must not act with that browser's session (an AsyncLocal):
            // nothing of that flow carries over but the culture, kept as before
            using (ExecutionContext.SuppressFlow())
            {
                _commandLoop ??= Task.Run(() =>
                {
                    CultureInfo.CurrentCulture = culture;
                    CultureInfo.CurrentUICulture = uiCulture;
                    return ProcessSiteCommandsAsync();
                });
            }
        }
    }

    /// <summary>
    /// Single consumer: commands run one at a time, so state changes cannot race.
    /// </summary>
    private async Task ProcessSiteCommandsAsync()
    {
        while (await _channel.Reader.WaitToReadAsync().ConfigureAwait(false))
        {
            while (_channel.Reader.TryRead(out var command))
            {
                try
                {
                    if (await ExecuteCommandAsync(command).ConfigureAwait(false))
                    {
                        return;
                    }
                }
                catch (Exception ex)
                {
                    // An escaping fault would kill the loop and strand every pending caller.
                    // Released before logging, so a failing logger cannot strand this one.
                    command.Fail(localizer[LK.Error.OperationFailed]);
                    logger.LifecycleCommandFailed(ex, command.GetType().Name, Configuration.Name);
                }
            }
        }
    }

    /// <summary>
    /// Runs one command and completes its caller; true when the loop must end (disposal).
    /// </summary>
    private async Task<bool> ExecuteCommandAsync(LifecycleCommand command)
    {
        switch (command)
        {
            case StartCommand start:
                start.Result.SetResult(ProcessStartCommand());
                break;

            case StopCommand stop:
                stop.Result.SetResult(await ProcessStopCommand(stop.CancellationToken).ConfigureAwait(false));
                break;

            case GetStateCommand state:
                state.Result.SetResult(BuildRuntimeState());
                break;

            case DisposeCommand:
                await ProcessDisposeCommand().ConfigureAwait(false);
                return true;

            default:
                break;
        }

        return false;
    }

    private ApiResult ProcessStartCommand()
    {
        if (_process?.HasExited == false)
        {
            logger.SiteAlreadyRunning(Configuration.Name);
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
            logger.ApplicationNotReadable(Configuration.Name, Configuration.ApplicationRealPath);
            return ApiResult.CreateFailure(localizer[LK.Error.ApplicationNotReadable, Configuration.ApplicationPath]);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException)
        {
            logger.ApplicationBinaryNotFound(Configuration.ApplicationRealPath);
            return ApiResult.CreateFailure(localizer[LK.Error.ApplicationBinaryNotFound, Configuration.ApplicationRealPath]);
        }

        var runtimeInfo = assemblyRuntimeDetector.Detect(Configuration.ApplicationRealPath);

        if (runtimeInfo is { IsCompatible: false })
        {
            // Only the result is localized: the log must stay greppable on a NAS set to any language
            logger.SiteStartBlockedIncompatible(Configuration.Name, runtimeInfo.Channel);

            return ApiResult.CreateFailure(localizer[LK.Error.RuntimeNotInstalled, runtimeInfo.Channel]);
        }

        try
        {
            var startInfo = CreateProcessStartInfo();
            _process = processRunner.Start(startInfo);

            logger.SiteStarted(Configuration.Name, _process.Id);
            return ApiResult.CreateSuccess();
        }
        catch (Exception ex)
        {
            logger.FailedToStartSite(ex, Configuration.Name);
            return ApiResult.CreateFailure(localizer[LK.Error.OperationFailed]);
        }
    }

    private async Task<ApiResult> ProcessStopCommand(CancellationToken cancellationToken)
    {
        if (_process?.HasExited != false)
        {
            logger.SiteAlreadyStopped(Configuration.Name);
            DisposeStaleProcess();
            return ApiResult.CreateSuccess();
        }

        var processToStop = _process;
        _process = null;

        try
        {
            await StopProcessAsync(processToStop, cancellationToken);
            logger.SiteStopped(Configuration.Name);
            return ApiResult.CreateSuccess();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or Win32Exception)
        {
            logger.SiteProcessNotFound(ex, Configuration.Name);
            return ApiResult.CreateSuccess();
        }
        catch (Exception ex)
        {
            logger.FailedToStopSite(ex, Configuration.Name);
            return ApiResult.CreateFailure(localizer[LK.Error.OperationFailed]);
        }
    }

    private WebSiteRuntimeState BuildRuntimeState() => new(_process?.HasExited == false);

    private async Task ProcessDisposeCommand()
    {
        logger.DisposingLifecycleManager(Configuration.Name);

        if (_process?.HasExited == false)
        {
            logger.ForceKillingProcessOnDispose(Configuration.Name);

            try
            {
                _process.Kill();
                await Task.Delay(ProcessKillCleanupDelayMs).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logger.FailedToKillProcessOnDispose(ex, Configuration.Name);
            }
        }

        DisposeStaleProcess();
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
            logger.ProcessAlreadyDead(Configuration.Name);
            return;
        }

        process.SendGracefulShutdownSignal();

        int timeoutSeconds = Configuration.ProcessTimeoutSeconds;
        logger.SentSigTerm(Configuration.Name, timeoutSeconds);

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
                logger.ProcessWaitTimeout(Configuration.Name, process.Id, timeoutSeconds * MillisecondsPerSecond);
                await ForceKillProcessAsync(process, cancellationToken);
            }
        }
    }

    private async Task ForceKillProcessAsync(IProcessHandle process, CancellationToken cancellationToken)
    {
        logger.DidNotStopGracefully(Configuration.Name);

        try
        {
            process.Kill();
            await Task.Delay(ProcessKillCleanupDelayMs, cancellationToken);
        }
        catch (Exception killEx)
        {
            logger.FailedToForceKill(killEx, Configuration.Name);
        }
    }

    private ProcessStartInfo CreateProcessStartInfo()
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = DotnetExecutable,
            Arguments = Configuration.ApplicationRealPath,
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

    #region Command Types

    private abstract record LifecycleCommand
    {
        /// <summary>
        /// Completes the waiting caller with a failure result when the handler throws.
        /// </summary>
        public abstract void Fail(string message);
    }

    private sealed record StartCommand(TaskCompletionSource<ApiResult> Result) : LifecycleCommand
    {
        public override void Fail(string message) => Result.TrySetResult(ApiResult.CreateFailure(message));
    }

    private sealed record StopCommand(TaskCompletionSource<ApiResult> Result, CancellationToken CancellationToken) : LifecycleCommand
    {
        public override void Fail(string message) => Result.TrySetResult(ApiResult.CreateFailure(message));
    }

    private sealed record GetStateCommand(TaskCompletionSource<WebSiteRuntimeState> Result) : LifecycleCommand
    {
        public override void Fail(string message) => Result.TrySetResult(new WebSiteRuntimeState(false));
    }

    private sealed record DisposeCommand : LifecycleCommand
    {
        public override void Fail(string message)
        {
            // Nothing awaits disposal.
        }
    }

    #endregion
}
