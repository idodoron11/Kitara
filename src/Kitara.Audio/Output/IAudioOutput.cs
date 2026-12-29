namespace Kitara.Audio;

/// <summary>
/// The audio output seam: where Audio's producer thread writes interleaved f32 frames.
/// Implementations: <see cref="DeviceAudioOutput"/> (the OS default device, shared mode),
/// <see cref="CaptureAudioOutput"/> (tests drain it on demand) and <see cref="NullAudioOutput"/>
/// (miniaudio's null backend, for lifecycle tests).
/// </summary>
/// <remarks>
/// One producer thread calls <see cref="Write"/> and <see cref="Flush"/>.
/// The control calls (open, start, stop, fade, close, dispose) must not overlap each other nor, except
/// for the fades, the producer. <see cref="IsFadedOut"/>, <see cref="FramesConsumed"/> and <see cref="UnderrunFrames"/> may be read from any thread. <see cref="DeviceLost"/> and
/// <see cref="Error"/> are raised on the output's own notification thread.
/// </remarks>
public interface IAudioOutput : IDisposable
{
    /// <summary>Opens the output. A sample rate of 0 asks for the device's own rate.</summary>
    /// <returns>The format the output actually runs at, or why it could not open.</returns>
    AudioOutputResult Open(AudioFormat format);

    /// <summary>The format of the open output; default while closed.</summary>
    AudioFormat Format { get; }

    AudioOutputResult Start();

    AudioOutputResult Stop();

    void Close();

    /// <summary>Copies as many whole frames as fit into the ring (about 1 s); never blocks.</summary>
    /// <returns>Frames accepted.</returns>
    int Write(ReadOnlySpan<float> interleavedFrames);

    /// <summary>
    /// Drops every frame written so far and puts <paramref name="replacement"/> in their place, in one
    /// step for the consumer: while running, its next read finds the replacement and not an empty ring.
    /// Frames written after the flush follow it.
    /// </summary>
    /// <param name="replacement">Interleaved frames; 4096 of them fit even when the ring is full.</param>
    /// <returns>Frames of <paramref name="replacement"/> accepted.</returns>
    int Flush(ReadOnlySpan<float> replacement = default);

    /// <summary>
    /// Sets the gain on everything the output plays, 0 (silent) to 1 (unchanged, as at first). It acts
    /// behind the ring, so it is heard at once, and glides there within 5 ms so it does not click. It
    /// stays when the output is closed and opened again. Any thread may call it, but not during Dispose.
    /// </summary>
    void SetVolume(double gain);

    /// <summary>
    /// Fades everything the output plays down to silence, from the level it has reached, and then holds:
    /// the output runs on but takes no more frames until <see cref="FadeIn"/>. It drops fast and then
    /// tails off: the gain is 1 − ln(p) / ln(100), with p the per cent of the time gone by, from 1 to
    /// 100. Zero, like all up to 5 ms, is a straight ramp of 5 ms. A fade out under way is never made
    /// longer. It acts behind the ring, beside the volume. A stopped output holds at once.
    /// </summary>
    void FadeOut(TimeSpan length);

    /// <summary>
    /// Ends the hold, or turns a fade out around: up to full level in a straight line, which takes
    /// <paramref name="length"/> from silence and less from a level already reached. Zero is full level
    /// at once, for the start of a file. When stopped, it does so from silence once it starts.
    /// </summary>
    void FadeIn(TimeSpan length);

    /// <summary>Whether the fade out asked for last has reached silence, so that the output holds.</summary>
    bool IsFadedOut { get; }

    /// <summary>Frames the output has actually consumed since it was opened (flushed frames excluded).</summary>
    long FramesConsumed { get; }

    /// <summary>
    /// The consumer's place in the stream of frames written since <see cref="Open"/>: every frame
    /// written before it has been played or dropped by a flush. Once a flush has been applied, the
    /// frames written after it start at the number of frames written before it, so a producer that
    /// counts what it writes can tell where the consumer is in what follows the flush.
    /// </summary>
    long ReadPosition { get; }

    /// <summary>
    /// Producer call: no frames follow until the next <see cref="Write"/>, so the silence after the
    /// last frame is not counted in <see cref="UnderrunFrames"/>. A write or a flush ends that state.
    /// </summary>
    void MarkEndOfStream();

    /// <summary>
    /// Silent frames the device played, other than in a hold, because the ring ran dry while frames were expected, since
    /// the output was opened. A capture output never underruns: its consumer waits for the producer.
    /// </summary>
    long UnderrunFrames { get; }

    /// <summary>The device stopped without being asked to.</summary>
    event EventHandler<AudioOutputErrorEventArgs>? DeviceLost;

    /// <summary>The backend reported an error while running.</summary>
    event EventHandler<AudioOutputErrorEventArgs>? Error;
}
