namespace Kitara.Library;

/// <summary>An <b>Entry</b> of the <b>Now Playing list</b> as the <b>Library</b> keeps it.</summary>
/// <param name="Track">The <b>Track</b> it holds; null for a file outside the Library.</param>
/// <param name="Path">The file it plays.</param>
/// <param name="CueTrack">Which track of the file, when its cue sheet divides it; else null.</param>
public sealed record SavedEntry(TrackId? Track, string Path, int? CueTrack = null);

/// <summary>What playback was doing when it was saved.</summary>
public enum SavedPlaybackState
{
    Stopped = 0,
    Paused = 1,
    Playing = 2,
}

/// <summary>Where playback was in the saved <b>Now Playing list</b>.</summary>
/// <param name="PlayingIndex">The playing <b>Entry</b>'s place in the list; null when there was none.</param>
/// <param name="PlayingPath">The playing Entry's file, which tells whether the place still holds it.</param>
/// <param name="Position">Where playback was in that Entry.</param>
/// <param name="State">What playback was doing.</param>
public sealed record SavedPlayback(int? PlayingIndex, string? PlayingPath, TimeSpan Position, SavedPlaybackState State)
{
    /// <summary>How many of the <b>Queued entries</b>, from the first, were queued since the playing Entry started: Queue Next goes on after them.</summary>
    public int QueuedSinceStart { get; init; }

    /// <summary>Playback stopped at the playing Entry's end because the user asked for that: Play starts the one that follows.</summary>
    public bool PlayGoesOn { get; init; }

    /// <summary>Nothing plays: what a new Library holds.</summary>
    public static SavedPlayback None { get; } = new(null, null, TimeSpan.Zero, SavedPlaybackState.Stopped);
}

/// <summary>The <b>Now Playing list</b> as the <b>Library</b> keeps it across restarts.</summary>
/// <param name="Entries">Every <b>Entry</b>, in list order.</param>
/// <param name="Playback">Where playback was in it.</param>
public sealed record SavedNowPlaying(IReadOnlyList<SavedEntry> Entries, SavedPlayback Playback)
{
    /// <summary>The places in <see cref="Entries"/> of the <b>Queued entries</b>, in the order they play.</summary>
    public IReadOnlyList<int> Queued { get; init; } = [];

    /// <summary>The places in <see cref="Entries"/> of those on the <b>Skip list</b>, in list order.</summary>
    public IReadOnlyList<int> Skipped { get; init; } = [];
}
