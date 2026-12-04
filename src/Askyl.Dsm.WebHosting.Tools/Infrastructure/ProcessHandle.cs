using System.Diagnostics;
using Askyl.Dsm.WebHosting.Logging;
using Microsoft.Extensions.Logging;

namespace Askyl.Dsm.WebHosting.Tools.Infrastructure;

/// <summary>
/// A running process, behind an interface so tests need no real one.
/// </summary>
public interface IProcessHandle : IDisposable
{
    int Id { get; }

    bool HasExited { get; }

    /// <summary>
    /// Sends a graceful shutdown signal (SIGTERM on Unix, CloseMainWindow on Windows).
    /// </summary>
    void SendGracefulShutdownSignal();

    Task WaitForExitAsync(CancellationToken cancellationToken);

    void Kill();
}

/// <summary>
/// <see cref="IProcessHandle"/> over a real <see cref="Process"/>.
/// </summary>
internal sealed class SystemProcessHandle(ILogger<ILogSystemProcessHandle> logger, Process process) : IProcessHandle
{
    private bool _isDisposed;

    public int Id => process.Id;
    public bool HasExited => process.HasExited;

    public void SendGracefulShutdownSignal()
    {
        if (process.HasExited)
        {
            return;
        }

        logger.SigTermSent(process.Id);

        try
        {
            ProcessTerminator.SendGracefulShutdownSignal(process);
        }
        catch (Exception ex)
        {
            logger.FailedToTerminateProcess(ex, process.Id);
            throw;
        }
    }

    public async Task WaitForExitAsync(CancellationToken cancellationToken)
    {
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

        logger.ProcessExited(process.Id, process.ExitCode);
    }

    public void Kill()
    {
        logger.SigKillSent(process.Id);
        process.Kill();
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
}
