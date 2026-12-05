namespace Askyl.Dsm.WebHosting.Tools.Threading;

/// <summary>
/// A component whose semaphore <see cref="SemaphoreLock"/> acquires.
/// </summary>
public interface ISemaphoreOwner
{
    SemaphoreSlim Semaphore { get; }
}

/// <summary>
/// Holds an owner's semaphore until disposed.
/// </summary>
public sealed class SemaphoreLock : IDisposable
{
    private readonly ISemaphoreOwner _owner;
    private int _disposed = 0;

    private SemaphoreLock(ISemaphoreOwner owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        _owner = owner;
    }

    /// <summary>
    /// Releases the semaphore once, however many times and threads dispose it.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.CompareExchange(ref _disposed, 1, 0) == 0)
        {
            _owner.Semaphore.Release();
        }
    }

    /// <summary>
    /// Acquires the semaphore, then runs <paramref name="onAcquired"/>; the lock is released if it throws.
    /// </summary>
    public static async Task<SemaphoreLock> AcquireAsync(
        ISemaphoreOwner owner,
        Func<Task>? onAcquired = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(owner);

        await owner.Semaphore.WaitAsync(cancellationToken);
        var lockInstance = new SemaphoreLock(owner);

        try
        {
            if (onAcquired != null)
            {
                await onAcquired();
            }

            return lockInstance;
        }
        catch
        {
            lockInstance.Dispose();
            throw;
        }
    }
}
