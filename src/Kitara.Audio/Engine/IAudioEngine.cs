namespace Kitara.Audio;

/// <summary>
/// Plays one file at a time through an <see cref="IAudioOutput"/>: a producer thread decodes it with
/// Kitara's FFmpeg, resamples it to the output's rate (soxr when present, else swr) and writes
/// interleaved f32 frames into the output's ring.
/// </summary>
/// <remarks>
/// The control calls (<see cref="Open"/>, <see cref="Play"/>, <see cref="Pause"/>, <see cref="Seek"/>, <see cref="Close"/>,
/// <see cref="IDisposable.Dispose"/>) come from one thread at a time (Playback's own thread).
/// <see cref="Position"/> may be read, and <see cref="SetVolume"/> called, from any thread. <see cref="Ended"/> and <see cref="Failed"/>
/// are raised on Audio's own threads (the producer or the output's notification thread).
/// </remarks>
public interface IAudioEngine : IDisposable
{
    /// <summary>
    /// Closes any open file, then opens <paramref name="path"/> and the output at the output's own
    /// rate, and fills the ring. Does not start: call <see cref="Play"/>. Never throws for a bad file.
    /// </summary>
    AudioOpenResult Open(string path);

    /// <summary>Starts or resumes the output.</summary>
    AudioError Play();

    /// <summary>Stops the output where it is; the ring keeps its frames, so <see cref="Play"/> resumes.</summary>
    AudioError Pause();

    /// <summary>
    /// Moves playback to <paramref name="position"/>, sample-exact, and keeps the output's state
    /// (a paused output stays paused). Frames already queued are flushed from the consumer side,
    /// so none of them play after the seek. A position past the end ends the file
    /// (<see cref="Ended"/>). Does nothing while no file is open.
    /// </summary>
    void Seek(TimeSpan position);

    /// <summary>
    /// Sets the gain on everything that plays, 0 (silent) to 1 (unchanged, as at first), for this file
    /// and those after it. It is heard at once, without a click. Any thread may call it, but not during Dispose.
    /// </summary>
    void SetVolume(double gain);

    /// <summary>Stops the producer and closes the file and the output.</summary>
    void Close();

    /// <summary>Where playback is in the open file, from frames the output has actually consumed.</summary>
    TimeSpan Position { get; }

    /// <summary>
    /// True once <see cref="Ended"/> has been raised for the open file, until the next seek, open or
    /// close. Lets a handler that runs later tell whether that Ended is still current.
    /// </summary>
    bool HasEnded { get; }

    /// <summary>Every frame of the open file has been consumed by the output.</summary>
    event EventHandler? Ended;

    /// <summary>Playback failed after the file opened (decode error, device lost, output error).</summary>
    event EventHandler<AudioFailedEventArgs>? Failed;

    /// <summary>
    /// The exact length of the open file, once counted, when <see cref="AudioFileInfo.DurationEstimated"/>
    /// said Open could only estimate it. Raised once, on a background thread, and never after the
    /// file was closed (or another opened).
    /// </summary>
    event EventHandler<TimeSpan>? DurationChanged;
}
