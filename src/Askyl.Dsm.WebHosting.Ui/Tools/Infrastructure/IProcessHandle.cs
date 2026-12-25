namespace Askyl.Dsm.WebHosting.Tools.Infrastructure;

/// <summary>
/// A site's running process, behind an interface so tests need no real one.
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
    /// Raised once the process has exited, whoever ended it, at once for a handler that comes later.
    /// </summary>
    event EventHandler? Exited;

    /// <summary>
    /// Asks the process, and every process it started, to stop (SIGTERM).
    /// </summary>
    void SendGracefulShutdownSignal();

    Task WaitForExitAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Kills the process and every process it started (SIGKILL).
    /// </summary>
    void Kill();
}
