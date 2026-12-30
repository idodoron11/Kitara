namespace Kitara.Audio.Tests;

/// <summary>A clock on which every wait is over at once: it moves on by that, and at no other time.</summary>
internal sealed class InstantTime : TimeProvider
{
    private long _ticks;

    /// <summary>All the waits together.</summary>
    public TimeSpan Waited => TimeSpan.FromTicks(Volatile.Read(ref _ticks));

    /// <summary>From here on no wait ends by itself. It is set once one has begun.</summary>
    public ManualResetEventSlim? Holds { get; set; }

    public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => Volatile.Read(ref _ticks);

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        if (Holds is { } holds)
        {
            holds.Set();
        }
        else if (dueTime >= TimeSpan.Zero)
        {
            Advance(dueTime);
            ThreadPool.QueueUserWorkItem(_ => callback(state));
        }

        return new Timer();
    }

    private sealed class Timer : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => true;

        public void Dispose() { }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
