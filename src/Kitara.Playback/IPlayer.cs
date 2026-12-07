namespace Kitara.Playback;

/// <summary>
/// Playback's single-file player (milestone 01): open a file (it starts playing), play, pause and
/// toggle. Every command is queued to Playback's own thread and returns at once; every change is
/// raised as <see cref="Changed"/> on that thread, carrying an immutable snapshot. While playing,
/// position updates are raised about 10 times a second.
/// </summary>
public interface IPlayer : IDisposable
{
    /// <summary>The latest snapshot (the one most recently raised).</summary>
    PlayerSnapshot Current { get; }

    /// <summary>Raised on Playback's own thread with the new snapshot.</summary>
    event EventHandler<PlayerSnapshot>? Changed;

    /// <summary>
    /// Opens <paramref name="path"/>, replacing any open file, and starts playing it. Completes once
    /// the open has succeeded or failed; a failure leaves the player stopped with the error in the
    /// snapshot. Never throws for a bad file.
    /// </summary>
    Task OpenAsync(string path);

    /// <summary>Resumes when paused; restarts from the start when stopped with a file.</summary>
    void Play();

    /// <summary>Pauses when playing.</summary>
    void Pause();

    /// <summary>Pauses when playing, plays otherwise.</summary>
    void TogglePlayPause();
}
