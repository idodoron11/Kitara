using Kitara.Library;

namespace Kitara.Playback;

/// <summary>
/// What Kitara plays: the <b>Now Playing list</b> and the transport over it. It alone tells the
/// single-file player which file to open, so everything that plays or shows what plays goes through
/// it. Every command is queued to Now Playing's own thread and returns at once; every change is
/// raised as <see cref="Changed"/> on that thread, carrying an immutable snapshot. Whatever starts an
/// <b>Entry</b> passes over those whose file is missing, <b>Not accessible</b> or fails to open
/// (<see cref="NowPlayingSnapshot.PassedOver"/>), and stops when none is left. The list comes back
/// from the last session first, before any command runs, with its playing Entry stopped at its start;
/// every change of it is saved in the open <b>Library</b>.
/// </summary>
public interface INowPlaying : IDisposable
{
    /// <summary>The latest snapshot (the one most recently raised).</summary>
    NowPlayingSnapshot Current { get; }

    /// <summary>Raised on Now Playing's own thread with the new snapshot; about 10 times a second while playing.</summary>
    event EventHandler<NowPlayingSnapshot>? Changed;

    /// <summary>
    /// Replaces the list with <paramref name="tracks"/>, in their order, and plays the one at
    /// <paramref name="start"/>. <b>Tracks</b> the <b>Library</b> no longer has are left out; when the
    /// one to start is among them, nothing changes. Completes once it plays or failed to.
    /// </summary>
    /// <param name="tracks">Read later on another thread: do not change it after the call.</param>
    Task PlayNowAsync(IReadOnlyList<TrackId> tracks, int start);

    /// <summary>
    /// Replaces the list with <paramref name="tracks"/>, in their order, and plays one picked at random,
    /// another than the <b>Track</b> that plays now if it can. Does nothing when the Library has none
    /// of them. Completes once one plays or all failed to.
    /// </summary>
    /// <param name="tracks">Read later on another thread: do not change it after the call.</param>
    Task PlayRandomAsync(IReadOnlyList<TrackId> tracks);

    /// <summary>
    /// Replaces the list with the one file at <paramref name="path"/> and plays it, without adding it
    /// to the Library. Completes once it plays or failed to.
    /// </summary>
    Task PlayFileAsync(string path);

    /// <summary>
    /// Starts the next <b>Entry</b> that can play; does nothing when there is none after the playing
    /// one, and stops when there is but none can play. With <see cref="RepeatMode.All"/> the first Entry
    /// follows the last; <see cref="RepeatMode.One"/> does not hold it back.
    /// </summary>
    void Next();

    /// <summary>
    /// Starts the playing Entry again when it plays and is past <see cref="NowPlaying.RestartThreshold"/>
    /// (<see cref="NowPlaying.RepeatOneRestartThreshold"/> with <see cref="RepeatMode.One"/>);
    /// otherwise (also while paused or stopped) starts the nearest earlier one that can play. Does
    /// nothing at the first Entry.
    /// </summary>
    void Previous();

    /// <summary>
    /// Starts the first of the next 128 <b>Upcoming entries</b> that is of another album than the
    /// playing one (from the list's first after its last with <see cref="RepeatMode.All"/>); does nothing
    /// when there is none. Entries without an album do not count.
    /// </summary>
    void NextAlbum();

    /// <summary>
    /// Goes back to the album before: finds the nearest of the 250 Entries before the playing one that
    /// is of another album, and starts the list's first Entry of that album. Does nothing when there
    /// is none, or with <see cref="RepeatMode.One"/>. Entries without an album do not count.
    /// </summary>
    void PreviousAlbum();

    /// <summary>Sets what plays when a <b>Track</b> or the list ends (off at first); what plays now goes on.</summary>
    void SetRepeat(RepeatMode mode);

    /// <summary>
    /// Clears <see cref="NowPlayingSnapshot.StopAfter"/> when it is set; otherwise sets it to the playing
    /// <b>Entry</b> (while stopped, to the one <see cref="Play"/> starts). At that Entry's end playback
    /// stops, whatever <see cref="SetRepeat"/> says, and the next Play starts the Entry that follows.
    /// Any stop, skip or new list clears it.
    /// </summary>
    void ToggleStopAfterCurrent();

    /// <summary>
    /// As <see cref="ToggleStopAfterCurrent"/>, for a chosen Entry; null clears it. When that Entry
    /// cannot play, playback stops before it. An Entry that is not in the list is ignored.
    /// </summary>
    void SetStopAfter(EntryId? entry);

    /// <summary>
    /// Resumes when paused; starts the playing Entry from its start when stopped, or the one after it
    /// when playback stopped at its end because of <see cref="NowPlayingSnapshot.StopAfter"/>.
    /// </summary>
    void Play();

    /// <summary>Pauses when playing.</summary>
    void Pause();

    /// <summary>Pauses when playing, plays otherwise.</summary>
    void TogglePlayPause();

    /// <summary>Stops; the playing Entry stays, at its start.</summary>
    void Stop();

    /// <summary>Moves within the playing Entry, clamped to it, while playing or paused.</summary>
    void Seek(TimeSpan position);
}
