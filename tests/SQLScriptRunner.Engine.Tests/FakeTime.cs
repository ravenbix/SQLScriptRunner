using System;
using System.Collections.Concurrent;
using System.Threading;

namespace SQLScriptRunner.Engine.Tests;

/// <summary>
/// A clock that never waits: each timer fires at once and moves the clock forward by its time.
/// <see cref="Waits"/> has the time of each timer, in order.
/// </summary>
public sealed class FakeTime : TimeProvider
{
    private long _offsetTicks;

    public ConcurrentQueue<TimeSpan> Waits { get; } = new();

    /// <summary>Runs when a timer starts, before it fires.</summary>
    public Action? Waiting { get; set; }

    public override DateTimeOffset GetUtcNow() => base.GetUtcNow().AddTicks(Interlocked.Read(ref _offsetTicks));

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        Waits.Enqueue(dueTime);
        Waiting?.Invoke();
        Interlocked.Add(ref _offsetTicks, dueTime.Ticks);
        ThreadPool.QueueUserWorkItem(_ => callback(state)); // not in CreateTimer: the caller has no timer yet
        return new Timer(_ => { }, null, Timeout.Infinite, Timeout.Infinite);
    }
}
