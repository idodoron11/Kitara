using Kitara.Library;

namespace Kitara.Playback;

/// <summary>What is kept of Now Playing across restarts, at one moment. The same list objects as at another moment mean the same lists.</summary>
/// <param name="Entries">The <b>Now Playing list</b>.</param>
/// <param name="Queued">Its <b>Queued entries</b>, in the order they play.</param>
/// <param name="Skipped">Its <b>Skip list</b>.</param>
/// <param name="Playback">Where playback is in it.</param>
internal sealed record SavedState(IReadOnlyList<Entry> Entries, IReadOnlyList<Entry> Queued, IReadOnlySet<EntryId> Skipped, SavedPlayback Playback)
{
    /// <summary>Whether nothing but the position in the playing Entry differs from <paramref name="other"/>.</summary>
    public bool IsSameButPosition(SavedState other) => this with { Playback = Playback with { Position = other.Playback.Position } } == other;
}
