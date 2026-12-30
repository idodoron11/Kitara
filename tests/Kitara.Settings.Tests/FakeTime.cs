using System.Diagnostics;

namespace Kitara.Settings.Tests;

/// <summary>A hand-written clock that only moves when a test advances it, firing the timers that fall due.</summary>
public sealed class FakeTime : TimeProvider
{
    private readonly List<FakeTimer> _timers = [];
    private long _runsSince; // 0: it stands still
    private DateTimeOffset _now = new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => _now.Ticks + (Interlocked.Read(ref _runsSince) is var since and not 0 ? Stopwatch.GetElapsedTime(since).Ticks : 0);

    /// <summary>From here on its timestamps go on by themselves too, for what waits by them while a test cleans up. Timers still wait for <see cref="Advance"/>.</summary>
    public void Run() => Interlocked.CompareExchange(ref _runsSince, Stopwatch.GetTimestamp(), 0);

    /// <summary>Calls <see cref="Run"/> when disposed. Declared after what waits by this time, it does so first, also when the test fails.</summary>
    public IDisposable RunAtEnd() => new End(this);

    private sealed class End(FakeTime time) : IDisposable
    {
        public void Dispose() => time.Run();
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new FakeTimer(this, callback, state);
        lock (_timers) _timers.Add(timer);
        timer.Change(dueTime, period);
        return timer;
    }

    /// <summary>Moves the clock on by <paramref name="by"/>, firing every timer that falls due on the way.</summary>
    public void Advance(TimeSpan by)
    {
        var end = _now + by;
        while (true)
        {
            FakeTimer? next;
            lock (_timers) next = _timers.Where(t => t.Due is { } due && due <= end).MinBy(t => t.Due);
            if (next is null) break;
            _now = next.Due!.Value;
            next.Fire();
        }

        _now = end;
    }

    private sealed class FakeTimer(FakeTime time, TimerCallback callback, object? state) : ITimer
    {
        private TimeSpan _period = Timeout.InfiniteTimeSpan;

        public DateTimeOffset? Due { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            Due = dueTime == Timeout.InfiniteTimeSpan ? null : time._now + dueTime;
            _period = period;
            return true;
        }

        public void Fire()
        {
            Due = _period == Timeout.InfiniteTimeSpan || _period == TimeSpan.Zero ? null : Due + _period;
            callback(state);
        }

        public void Dispose()
        {
            Due = null;
            lock (time._timers) time._timers.Remove(this);
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
