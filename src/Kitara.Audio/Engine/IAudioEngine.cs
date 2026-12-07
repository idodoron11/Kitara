namespace Kitara.Audio;

/// <summary>
/// Plays one file at a time through an <see cref="IAudioOutput"/>: a producer thread decodes it with
/// Kitara's FFmpeg, resamples it to the output's rate (soxr when present, else swr) and writes
/// interleaved f32 frames into the output's ring.
/// </summary>
/// <remarks>
/// The control calls (<see cref="Open"/>, <see cref="Play"/>, <see cref="Pause"/>, <see cref="Close"/>,
/// <see cref="IDisposable.Dispose"/>) come from one thread at a time (Playback's own thread).
/// <see cref="Position"/> may be read from any thread. <see cref="Ended"/> and <see cref="Failed"/>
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

    /// <summary>Stops the producer and closes the file and the output.</summary>
    void Close();

    /// <summary>The format the output runs at; default while closed.</summary>
    AudioFormat OutputFormat { get; }

    /// <summary>Where playback is in the open file, from frames the output has actually consumed.</summary>
    TimeSpan Position { get; }

    /// <summary>Every frame of the open file has been consumed by the output.</summary>
    event EventHandler? Ended;

    /// <summary>Playback failed after the file opened (decode error, device lost, output error).</summary>
    event EventHandler<AudioFailedEventArgs>? Failed;
}
