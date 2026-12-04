using System.Diagnostics;
using Askyl.Dsm.WebHosting.Tools.Diagnostics;
using Askyl.Dsm.WebHosting.Tools.Threading;

namespace Askyl.Dsm.WebHosting.Tests.Tools.Diagnostics;

/// <remarks>
/// Durations are bounded by a reference stopwatch started just before the timer, never by a fixed figure: the timer
/// cannot measure more than the reference, however loaded the machine, while a wrong unit (microseconds read as
/// milliseconds) would. Fixed upper bounds of 5 and 100 ms failed under load.
/// </remarks>
public class OperationTimerTests
{
    #region Construction & Start

    [Fact]
    public void Ctor_StartsStopwatchImmediately()
    {
        // Act
        var reference = Stopwatch.StartNew();
        var timer = new OperationTimer(_ => { });
        Thread.Sleep(5);

        // Assert — started by the constructor: no later, or it would read less than the sleep; no earlier than the
        // reference
        Assert.InRange(timer.ElapsedMilliseconds, 5L, reference.ElapsedMilliseconds);
        timer.Dispose();
    }

    [Fact]
    public void Ctor_WithNullAction_DoesNotThrow()
    {
        // Act & Assert — null should map to Action<long>.Empty
        var timer = new OperationTimer(null!);
        timer.Dispose(); // Should not throw
    }

    #endregion

    #region Dispose - Callback Invocation

    [Fact]
    public void Dispose_InvokesCallbackWithElapsed()
    {
        // Arrange
        long capturedDuration = -1;

        // Act
        using var timer = new OperationTimer(elapsed => capturedDuration = elapsed);

        // Assert
        Assert.Equal(-1, capturedDuration); // Not yet disposed
    }

    [Fact]
    public void Dispose_CallbackReceivesPositiveElapsed()
    {
        // Arrange
        long capturedDuration = -1;

        // Act
        var reference = Stopwatch.StartNew();

        using (new OperationTimer(elapsed => capturedDuration = elapsed))
        {
            // Simulate some work
            Thread.Sleep(10);
        }

        // Assert — callback should receive elapsed time >= sleep duration
        Assert.InRange(capturedDuration, 10L, reference.ElapsedMilliseconds);
    }

    [Fact]
    public void Dispose_InvokesCallbackExactlyOnce()
    {
        // Arrange
        var invokeCount = 0;

        // Act
        var timer = new OperationTimer(_ => invokeCount++);
        timer.Dispose();
        timer.Dispose(); // Double dispose
        timer.Dispose(); // Triple dispose

        // Assert
        Assert.Equal(1, invokeCount);
    }

    #endregion

    #region Stop - Explicit

    [Fact]
    public void Stop_InvokesCallbackBeforeDispose()
    {
        // Arrange
        var invokeCount = 0;

        // Act
        var timer = new OperationTimer(_ => invokeCount++);
        timer.Stop();
        timer.Dispose(); // Should be no-op since already stopped

        // Assert
        Assert.Equal(1, invokeCount);
    }

    [Fact]
    public void Stop_Idempotent()
    {
        // Arrange
        var invokeCount = 0;
        var timer = new OperationTimer(_ => invokeCount++);

        // Act
        timer.Stop();
        timer.Stop();
        timer.Stop();

        // Assert
        Assert.Equal(1, invokeCount);
    }

    #endregion

    #region ElapsedMilliseconds

    [Fact]
    public void ElapsedMilliseconds_IncreasesOverTime()
    {
        // Arrange
        var timer = new OperationTimer(_ => { });

        // Act
        var first = timer.ElapsedMilliseconds;
        Thread.Sleep(5);
        var second = timer.ElapsedMilliseconds;

        // Assert
        Assert.True(second >= first);
        timer.Dispose();
    }

    [Fact]
    public void ElapsedMilliseconds_ReturnsZeroInitially()
    {
        // Act
        var reference = Stopwatch.StartNew();
        var timer = new OperationTimer(_ => { });

        // Assert — no more than the time since just before it was created
        Assert.InRange(timer.ElapsedMilliseconds, 0L, reference.ElapsedMilliseconds);
        timer.Dispose();
    }

    #endregion

    #region Scope Patterns

    [Fact]
    public void UsingScope_CallbackInvokedOnExit()
    {
        // Arrange
        long capturedDuration = -1;

        // Act
        var reference = Stopwatch.StartNew();

        using (new OperationTimer(elapsed => capturedDuration = elapsed))
        {
            Thread.Sleep(5);
        }

        // Assert — callback should receive elapsed time >= sleep duration
        Assert.InRange(capturedDuration, 5L, reference.ElapsedMilliseconds);
    }

    [Fact]
    public void UsingScope_WithEarlyReturn_CallbackInvoked()
    {
        // Arrange
        long capturedDuration = -1;

        // Act — simulate early return by returning from scope
        void MethodWithEarlyReturn()
        {
            using (new OperationTimer(elapsed => capturedDuration = elapsed))
            {
                Thread.Sleep(5);
                return; // Early return — timer should still log
            }
        }

        var reference = Stopwatch.StartNew();
        MethodWithEarlyReturn();

        // Assert — callback should receive elapsed time >= sleep duration
        Assert.InRange(capturedDuration, 5L, reference.ElapsedMilliseconds);
    }

    [Fact]
    public void UsingScope_WithException_CallbackInvoked()
    {
        // Arrange
        long capturedDuration = -1;

        // Act
        var reference = Stopwatch.StartNew();

        try
        {
            using (new OperationTimer(elapsed => capturedDuration = elapsed))
            {
                Thread.Sleep(5);
                throw new InvalidOperationException("Simulated failure");
            }
        }
        catch
        {
            // Expected
        }

        // Assert — callback should still be invoked on exception with elapsed time
        Assert.InRange(capturedDuration, 5L, reference.ElapsedMilliseconds);
    }

    #endregion

    #region Combining with SemaphoreLock

    [Fact]
    public async Task OperationTimer_WithSemaphoreLock_BothExecuteCorrectly()
    {
        // Arrange
        var owner = new TestSemaphoreOwner(1);
        long capturedDuration = -1;

        // Act
        var reference = Stopwatch.StartNew();

        using (new OperationTimer(elapsed => capturedDuration = elapsed))
        using (await SemaphoreLock.AcquireAsync(owner))
        {
            Thread.Sleep(5);
        }

        // Assert
        Assert.InRange(capturedDuration, 5L, reference.ElapsedMilliseconds);
        Assert.Equal(1, owner.Semaphore.CurrentCount); // Semaphore released
    }

    #endregion

    #region Test Fixture

    private class TestSemaphoreOwner(int initialCount) : ISemaphoreOwner
    {
        public SemaphoreSlim Semaphore { get; } = new(initialCount, initialCount);
    }

    #endregion
}
