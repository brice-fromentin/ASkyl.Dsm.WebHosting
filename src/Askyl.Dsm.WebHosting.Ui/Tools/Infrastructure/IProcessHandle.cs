namespace Askyl.Dsm.WebHosting.Ui.Tools.Infrastructure;

/// <summary>
/// A site's running process, behind an interface so tests need no real one.
/// </summary>
public interface IProcessHandle
{
    /// <summary>
    /// Whether the process has ended, whoever ended it.
    /// </summary>
    bool HasExited { get; }

    /// <summary>
    /// The process's exit code, once it has exited.
    /// </summary>
    int ExitCode { get; }

    /// <summary>
    /// Asks the process, and every process it started, to stop (SIGTERM).
    /// </summary>
    void SendGracefulShutdownSignal();

    /// <summary>
    /// Ends once the process has exited, whoever ended it.
    /// </summary>
    Task WaitForExitAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Kills the process and every process it started (SIGKILL).
    /// </summary>
    void Kill();
}
