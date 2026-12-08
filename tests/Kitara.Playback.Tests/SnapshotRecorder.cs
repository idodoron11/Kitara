using Kitara.Playback;

namespace Kitara.Playback.Tests;

/// <summary>Records every snapshot a player raises, and the thread it was raised on.</summary>
public sealed class SnapshotRecorder : IDisposable
{
    private readonly IPlayer _player;
    private readonly List<(PlayerSnapshot Snapshot, string? Thread)> _seen = [];

    public SnapshotRecorder(IPlayer player)
    {
        _player = player;
        _player.Changed += OnChanged;
    }

    public IReadOnlyList<(PlayerSnapshot Snapshot, string? Thread)> Seen
    {
        get { lock (_seen) return [.. _seen]; }
    }

    /// <summary>Waits until a raised snapshot matches, and returns it.</summary>
    public PlayerSnapshot WaitFor(Func<PlayerSnapshot, bool> match, int timeoutMs = 10_000)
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

    private void OnChanged(object? sender, PlayerSnapshot snapshot)
    {
        lock (_seen)
        {
            _seen.Add((snapshot, Thread.CurrentThread.Name));
            Monitor.PulseAll(_seen);
        }
    }

    public void Dispose() => _player.Changed -= OnChanged;
}
