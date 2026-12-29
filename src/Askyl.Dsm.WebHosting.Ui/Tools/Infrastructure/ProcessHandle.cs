using System.Diagnostics;

namespace Askyl.Dsm.WebHosting.Ui.Tools.Infrastructure;

/// <summary>
/// A running process, behind an interface so tests need no real one.
/// </summary>
public interface IProcessHandle : IDisposable
{
    int Id { get; }

    bool HasExited { get; }

    /// <summary>
    /// The process's exit code, once it has exited.
    /// </summary>
    int ExitCode { get; }

    /// <summary>
    /// Raised once the process has exited, whoever ended it; never after disposal. Subscribe before anything reads
    /// <see cref="HasExited"/>: a process that exited before the first subscription raises it then, unless that read saw
    /// the exit first, which raises it to no handler (<see cref="Process.Exited"/>).
    /// </summary>
    event EventHandler? Exited;

    /// <summary>
    /// Sends a graceful shutdown signal (SIGTERM).
    /// </summary>
    void SendGracefulShutdownSignal();

    Task WaitForExitAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Kills the process and every process it started (SIGKILL).
    /// </summary>
    void Kill();
}

/// <summary>
/// <see cref="IProcessHandle"/> over a real <see cref="Process"/>.
/// </summary>
internal sealed partial class SystemProcessHandle(ILogger<SystemProcessHandle> logger, Process process) : IProcessHandle
{
    private bool _isDisposed;

    public int Id => process.Id;
    public bool HasExited => process.HasExited;
    public int ExitCode => process.ExitCode;

    public event EventHandler? Exited
    {
        // Watched once a handler is in place, so the exit of a process that died before still reaches it
        add
        {
            process.Exited += value;
            process.EnableRaisingEvents = true;
        }
        remove => process.Exited -= value;
    }

    public void SendGracefulShutdownSignal()
    {
        if (process.HasExited)
        {
            return;
        }

        LogSigTermSent(process.Id);

        try
        {
            ProcessTerminator.SendGracefulShutdownSignal(process);
        }
        catch (Exception ex)
        {
            LogFailedToTerminateProcess(ex, process.Id);
            throw;
        }
    }

    public async Task WaitForExitAsync(CancellationToken cancellationToken)
    {
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

        LogProcessExited(process.Id, process.ExitCode);
    }

    public void Kill()
    {
        LogSigKillSent(process.Id);
        // The whole tree: a site's own children would otherwise outlive it, holding what it held
        process.Kill(entireProcessTree: true);
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        process.Dispose();
        _isDisposed = true;
    }

    #region Logging

    /// <summary>
    /// Logs SIGTERM signal sent to process.
    /// </summary>
    [LoggerMessage(EventId = 2600001, Level = LogLevel.Information, Message = "Sending SIGTERM to process {ProcessId}")]
    private partial void LogSigTermSent(int processId);

    /// <summary>
    /// Logs failure to terminate process.
    /// </summary>
    [LoggerMessage(EventId = 2600002, Level = LogLevel.Error, Message = "Failed to terminate process {ProcessId}")]
    private partial void LogFailedToTerminateProcess(Exception ex, int processId);

    /// <summary>
    /// Logs process exit with exit code.
    /// </summary>
    [LoggerMessage(EventId = 2600003, Level = LogLevel.Information, Message = "Process {ProcessId} exited with code {ExitCode}")]
    private partial void LogProcessExited(int processId, int exitCode);

    /// <summary>
    /// Logs SIGKILL signal sent to process.
    /// </summary>
    [LoggerMessage(EventId = 2600004, Level = LogLevel.Warning, Message = "Sending SIGKILL to process {ProcessId} and its children")]
    private partial void LogSigKillSent(int processId);

    #endregion
}
