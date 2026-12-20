namespace Askyl.Dsm.WebHosting.Tests;

/// <summary>
/// A clock that moves only when told to, firing each timer it created at its due time, then once per period, and
/// setting its own time to each firing as a real clock would.
/// </summary>
public sealed class ManualTimeProvider : TimeProvider
{
    readonly List<ManualTimer> _timers = [];
    long _timestamp;

    public int ActiveTimers => _timers.Count;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => _timestamp;

    // Moves with the timestamp from a fixed instant, so every run reads the same wall clock
    public override DateTimeOffset GetUtcNow() => new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero).AddTicks(_timestamp);

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(() => callback(state), () => _timestamp, stopped => _timers.Remove(stopped));
        timer.Change(dueTime, period);
        _timers.Add(timer);
        return timer;
    }

    public void Advance(TimeSpan duration)
    {
        var end = _timestamp + duration.Ticks;

        while (_timers.Where(timer => timer.DueAt <= end).MinBy(timer => timer.DueAt) is { } due)
        {
            _timestamp = due.DueAt;
            due.Fire();
        }

        _timestamp = end;
    }

    /// <summary>
    /// <see cref="Advance"/> off the caller's synchronization context: what the timers complete then continues inline, as
    /// on a server's timer thread, and is done when this returns. On xUnit's context it would be posted, and an assertion
    /// that something did not happen could run before it does.
    /// </summary>
    public void AdvanceInline(TimeSpan duration)
    {
        var context = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);

        try
        {
            Advance(duration);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(context);
        }
    }

    sealed class ManualTimer(Action fire, Func<long> now, Action<ManualTimer> stop) : ITimer
    {
        TimeSpan _period;

        public long DueAt { get; private set; } = Int64.MaxValue;

        public void Fire()
        {
            // A period that is not positive, Timeout.InfiniteTimeSpan included, fires once, as System.Threading.Timer does
            DueAt = _period > TimeSpan.Zero ? DueAt + _period.Ticks : Int64.MaxValue;
            fire();
        }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            DueAt = dueTime == Timeout.InfiniteTimeSpan ? Int64.MaxValue : now() + dueTime.Ticks;
            _period = period;
            return true;
        }

        public void Dispose() => stop(this);

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>
/// Starts every timer already due: a deadline has passed before the call it bounds begins.
/// </summary>
public sealed class ExpiredTimeProvider : TimeProvider
{
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        => System.CreateTimer(callback, state, TimeSpan.Zero, period);
}
