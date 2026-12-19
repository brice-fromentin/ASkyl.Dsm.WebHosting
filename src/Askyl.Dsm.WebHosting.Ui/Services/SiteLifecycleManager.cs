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
public sealed class SiteLifecycleManager(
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
        => RunExclusiveAsync(nameof(StartAsync), logger.CannotStartSiteDisposing, () => Task.FromResult(StartSite()));

    /// <summary>
    /// Stops the process gracefully, killing it after the timeout; succeeds if it is already stopped.
    /// </summary>
    public Task<ApiResult> StopAsync(CancellationToken cancellationToken = default)
        => RunExclusiveAsync(nameof(StopAsync), logger.CannotStopSiteDisposing, () => StopSiteAsync(cancellationToken));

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
            logger.LifecycleCommandFailed(ex, operationName, Configuration.Name);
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

            // The process's output readers run as long as the site: they must not keep the session and culture of the
            // administrator who started it, which the execution context carries
            using (ExecutionContext.SuppressFlow())
            {
                _process = processRunner.Start(startInfo);
            }

            logger.SiteStarted(Configuration.Name, _process.Id);
            return ApiResult.CreateSuccess();
        }
        catch (Exception ex)
        {
            logger.FailedToStartSite(ex, Configuration.Name);
            return ApiResult.CreateFailure(localizer[LK.Error.OperationFailed]);
        }
    }

    private async Task<ApiResult> StopSiteAsync(CancellationToken cancellationToken)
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
        catch (Exception ex)
        {
            // Nothing awaits disposal: a fault would go unobserved
            logger.LifecycleCommandFailed(ex, nameof(Dispose), Configuration.Name);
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
}
