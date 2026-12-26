using Kitara.Playback;

namespace Kitara.Playback.Tests;

/// <summary>Records every snapshot a player raises, and the thread it was raised on.</summary>
public sealed class SnapshotRecorder : SnapshotRecorder<PlayerSnapshot>
{
    private readonly IPlayer _player;

    public SnapshotRecorder(IPlayer player)
    {
        _player = player;
        _player.Changed += OnChanged;
    }

    public override void Dispose() => _player.Changed -= OnChanged;
}

/// <summary>Records every snapshot Now Playing raises, and the thread it was raised on.</summary>
public sealed class NowPlayingRecorder : SnapshotRecorder<NowPlayingSnapshot>
{
    private readonly INowPlaying _nowPlaying;

    public NowPlayingRecorder(INowPlaying nowPlaying)
    {
        _nowPlaying = nowPlaying;
        _nowPlaying.Changed += OnChanged;
    }

    public override void Dispose() => _nowPlaying.Changed -= OnChanged;
}

/// <summary>Records raised snapshots of one kind; a derived class subscribes <see cref="OnChanged"/>.</summary>
public abstract class SnapshotRecorder<T> : IDisposable
{
    private readonly List<(T Snapshot, string? Thread)> _seen = [];

    public IReadOnlyList<(T Snapshot, string? Thread)> Seen
    {
        get { lock (_seen) return [.. _seen]; }
    }

    /// <summary>Waits until a raised snapshot matches, and returns it.</summary>
    public T WaitFor(Func<T, bool> match, int timeoutMs = 10_000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        lock (_seen)
        {
            while (true)
            {
                foreach (var (snapshot, _) in _seen)
                    if (match(snapshot)) return snapshot;
                var left = deadline - DateTime.UtcNow;
                Assert.True(left > TimeSpan.Zero, "no matching snapshot was raised");
                Monitor.Wait(_seen, left);
            }
        }
    }

    public void Clear()
    {
        lock (_seen) _seen.Clear();
    }

    protected void OnChanged(object? sender, T snapshot)
    {
        lock (_seen)
        {
            _seen.Add((snapshot, Thread.CurrentThread.Name));
            Monitor.PulseAll(_seen);
        }
    }

    public abstract void Dispose();
}
