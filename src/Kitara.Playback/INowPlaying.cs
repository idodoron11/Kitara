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
    /// Replaces the list with <paramref name="tracks"/>, in their order, and plays the first that the
    /// <b>Library</b> still has; does nothing when it has none. Completes once one plays or all failed to.
    /// </summary>
    /// <param name="tracks">Read later on another thread: do not change it after the call.</param>
    Task PlayNowAsync(IReadOnlyList<TrackId> tracks);

    /// <summary>
    /// Replaces the list with the whole album of <paramref name="track"/>, by disc and track number, and
    /// plays it from its first Track, or with <paramref name="startAtTrack"/> from <paramref name="track"/>.
    /// A Track without an album then plays alone; without <paramref name="startAtTrack"/> it changes nothing.
    /// </summary>
    Task PlayAlbumNowAsync(TrackId track, bool startAtTrack);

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
    /// Adds <paramref name="tracks"/>, in their order, as <b>Queued entries</b> after the playing
    /// Entry and everything queued since it started. <b>Tracks</b> the <b>Library</b> no longer has are
    /// left out. Nothing starts by itself. Completes once they are in the list.
    /// </summary>
    /// <param name="tracks">Read later on another thread: do not change it after the call.</param>
    /// <returns>With <see cref="DuplicateTracks.Report"/>, those already in the list, when that kept all from being added; else none.</returns>
    Task<IReadOnlyList<TrackId>> QueueNextAsync(IReadOnlyList<TrackId> tracks, DuplicateTracks duplicates = DuplicateTracks.Add);

    /// <summary>
    /// Adds <paramref name="tracks"/> as <b>Queued entries</b> directly after the playing Entry and
    /// starts the first of them that can play; what was queued plays after them. Otherwise as
    /// <see cref="QueueNextAsync"/>.
    /// </summary>
    Task<IReadOnlyList<TrackId>> QueueNextAndPlayAsync(IReadOnlyList<TrackId> tracks, DuplicateTracks duplicates = DuplicateTracks.Add);

    /// <summary>
    /// Adds <paramref name="tracks"/>, in their order, at the end of the list. They are ordinary
    /// Entries, not Queued ones. Otherwise as <see cref="QueueNextAsync"/>.
    /// </summary>
    Task<IReadOnlyList<TrackId>> QueueLastAsync(IReadOnlyList<TrackId> tracks, DuplicateTracks duplicates = DuplicateTracks.Add);

    /// <summary>
    /// Adds the whole album of <paramref name="track"/>, by disc and track number, as <b>Queued
    /// entries</b>. When nothing is queued, the Entries that follow the playing one on its own album
    /// play first: they become Queued entries before it, where they are. Otherwise the album goes
    /// where <see cref="QueueNextAsync"/> puts Tracks. Does nothing for a Track without an album.
    /// </summary>
    Task<IReadOnlyList<TrackId>> QueueAlbumNextAsync(TrackId track, DuplicateTracks duplicates = DuplicateTracks.Add);

    /// <summary>
    /// Starts the next <b>Entry</b> that can play; does nothing when there is none after the playing
    /// one, and stops when there is but none can play.
    /// </summary>
    void Next();

    /// <summary>
    /// Starts the playing Entry again when it plays and is past <see cref="NowPlaying.RestartThreshold"/>;
    /// otherwise (also while paused or stopped) starts the nearest earlier one that can play. Does
    /// nothing at the first Entry.
    /// </summary>
    void Previous();

    /// <summary>
    /// Starts the first of the next 128 <b>Upcoming entries</b> that is of another album than the
    /// playing one; does nothing when there is none. Entries without an album do not count.
    /// </summary>
    void NextAlbum();

    /// <summary>
    /// Goes back to the album before: finds the nearest of the 250 Entries before the playing one that
    /// is of another album, and starts the list's first Entry of that album. Does nothing when there
    /// is none. Entries without an album do not count.
    /// </summary>
    void PreviousAlbum();

    /// <summary>Resumes when paused; starts the playing Entry from its start when stopped, or the first to play when there is none.</summary>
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
