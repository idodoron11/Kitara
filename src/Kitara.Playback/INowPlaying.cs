using Kitara.Library;

namespace Kitara.Playback;

/// <summary>
/// What Kitara plays: the <b>Now Playing list</b> and the transport over it. It alone tells the
/// single-file player which file to open, so everything that plays or shows what plays goes through
/// it. Every command is queued to Now Playing's own thread and returns at once; every change is
/// raised as <see cref="Changed"/> on that thread, carrying an immutable snapshot.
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
    Task QueueNextAsync(IReadOnlyList<TrackId> tracks);

    /// <summary>Starts the next <b>Entry</b>; does nothing when there is none.</summary>
    void Next();

    /// <summary>Resumes when paused; starts the playing Entry from its start when stopped.</summary>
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
