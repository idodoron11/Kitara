using System.Collections.Concurrent;

namespace Kitara.Audio.Tests;

/// <summary>
/// Which waits for disks were in vain from here on, by how long each was given. That is how long a disk that hangs holds anybody up. A clock would also count how long a busy
/// computer takes to go on with a thread.
/// </summary>
internal sealed class WaitsInVain
{
    private readonly ConcurrentQueue<double> _each = new();

    public WaitsInVain(params ReadOnlySpan<DiskPatience> of)
    {
        foreach (var patience in of)
        {
            patience.Waited = (time, answers) =>
            {
                if (!answers) _each.Enqueue(time.TotalMilliseconds);
            };
        }
    }

    /// <summary>In ms.</summary>
    public IReadOnlyCollection<double> Each => _each;

    /// <summary>In ms.</summary>
    public double Total => _each.Sum();
}
