using Askyl.Dsm.WebHosting.Ui.Tools.Infrastructure;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Services;

/// <summary>
/// A site's process that ends when a test says so, once signalled or killed.
/// </summary>
internal sealed class FakeProcessHandle : IProcessHandle
{
    readonly TaskCompletionSource _exit = new();

    public int GracefulShutdowns { get; private set; }

    public int Kills { get; private set; }

    /// <summary>
    /// Goes on running after its graceful signal, as a site finishing its requests does.
    /// </summary>
    public bool IgnoresShutdown { get; init; }

    /// <summary>
    /// Thrown by the graceful signal when set, as a keeper that is gone does.
    /// </summary>
    public Exception? GracefulShutdownFailure { get; init; }

    public Action? OnWatched { get; set; }

    /// <summary>
    /// Its keeper is gone and the site with it, but nobody reported it yet.
    /// </summary>
    public bool IsLost { get; set; }

    public bool HasExited => IsLost || _exit.Task.IsCompleted;

    public int ExitCode { get; private set; }

    public Task WaitForExitAsync(CancellationToken cancellationToken)
    {
        OnWatched?.Invoke();
        return _exit.Task.WaitAsync(cancellationToken);
    }

    public void SendGracefulShutdownSignal()
    {
        GracefulShutdowns++;

        if (GracefulShutdownFailure is not null)
        {
            throw GracefulShutdownFailure;
        }

        if (!IgnoresShutdown)
        {
            End(0);
        }
    }

    public void Kill()
    {
        Kills++;
        End(137);
    }

    /// <summary>
    /// Ends the process, as a crash or the kernel's OOM killer also does. Off the caller's synchronization context, as
    /// <see cref="ManualTimeProvider.AdvanceInline"/>: what follows is done, or waits for the site's lock, when this returns.
    /// </summary>
    public void End(int exitCode)
    {
        ExitCode = exitCode;
        var context = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);

        try
        {
            _exit.TrySetResult();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(context);
        }
    }
}
