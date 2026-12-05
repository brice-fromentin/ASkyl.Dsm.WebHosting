using System.Diagnostics;

namespace Askyl.Dsm.WebHosting.Tools.Diagnostics;

/// <summary>
/// Times from construction and passes the elapsed milliseconds to a callback once, on <see cref="Stop"/> or disposal.
/// </summary>
public struct OperationTimer(Action<long> onElapsed) : IDisposable
{
    private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
    private readonly Action<long> _onElapsed = onElapsed ?? (_ => { });
    private bool _disposed = false;

    public readonly long ElapsedMilliseconds => _stopwatch.ElapsedMilliseconds;

    /// <summary>
    /// Stops the timer and invokes the callback; later calls do nothing.
    /// </summary>
    public void Stop()
    {
        if (_disposed)
        {
            return;
        }

        var elapsed = _stopwatch.ElapsedMilliseconds;
        _stopwatch.Stop();
        _disposed = true;

        _onElapsed(elapsed);
    }

    void IDisposable.Dispose() => Stop();

    public void Dispose() => Stop();
}
