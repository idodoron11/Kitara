namespace Kitara.Audio;

/// <summary>
/// The audio output seam: where Audio's producer threads write interleaved f32 frames. It has two
/// decks, 0 and 1, each with the frames of one file: one plays while the next file waits in the other,
/// and where the stream of the first ends, the second can follow without a gap (<see cref="SetJoin"/>), or
/// begin before that so that both are heard together (<see cref="SetOverlappingJoin"/>).
/// Implementations: <see cref="DeviceAudioOutput"/> (a device of the system),
/// <see cref="CaptureAudioOutput"/> (tests drain it on demand) and <see cref="NullAudioOutput"/>
/// (miniaudio's null backend, for lifecycle tests).
/// </summary>
/// <remarks>
/// One producer thread for each deck calls <see cref="Write"/>, <see cref="Flush"/>, <see cref="ResizeDeck"/> and <see cref="MarkEndOfStream"/>.
/// The control calls (list devices, open, silence, reopen, ask whether the default device has moved, start, stop, join, play a deck,
/// fade, close, dispose) must not overlap each other nor, for open, reopen, start, stop, close and dispose, a producer.
/// <see cref="HasFailed"/>, <see cref="Ticks"/>, <see cref="IsFadedOut"/>, <see cref="PlayingDeck"/>, <see cref="IsOverlapping"/>,
/// <see cref="ReadPosition"/>, <see cref="FramesConsumed"/> and <see cref="UnderrunFrames"/> may be read from any thread. <see cref="DeviceLost"/>,
/// <see cref="Error"/> and <see cref="DefaultDeviceChanged"/> are raised on the output's own notification thread.
/// </remarks>
public interface IAudioOutput : IDisposable
{
    /// <summary>The devices it can be opened on now, in either mode. It can take a while. Empty when there are none; null when the system doesn't say.</summary>
    IReadOnlyList<AudioDevice>? ListDevices();

    /// <summary>Whether a device can be opened exclusively.</summary>
    bool SupportsExclusive { get; }

    /// <summary>
    /// Opens the output. A sample rate of 0 asks for the device's own rate. In shared mode a device has only that one. Exclusively it runs at
    /// the rate asked for, or at its own when it refuses that. Only a named device can be had exclusively.
    /// </summary>
    /// <param name="device">
    /// One of <see cref="ListDevices"/>, or as saved from there; null for the system's default device. Where the modes have devices of
    /// their own, one of the other mode stands for the same one in this mode, if there is one.
    /// </param>
    /// <returns>The format the output actually runs at, or why it could not open.</returns>
    AudioOutputResult Open(AudioFormat format, AudioDevice? device = null);

    /// <summary>
    /// Has everything the output plays fall silent within 5 ms, without a click, beside any fade under way, and holds it
    /// there until <see cref="Reopen"/>. A device that takes no more frames without saying so never <see cref="IsSilenced"/>.
    /// </summary>
    void Silence();

    /// <summary><see cref="Silence"/> has been reached. At once for an output that is stopped, held or has failed.</summary>
    bool IsSilenced { get; }

    /// <summary>
    /// Goes on with another device, or the same again, at a rate as for <see cref="Open"/>: stopped, and with empty decks whose positions start at 0, which the host fills
    /// from where each was. The rest stays as it was: which deck plays, an overlap with the gains reached, a fade or
    /// a hold. Only a join that was set is taken back, and an overlap that was being cut short is over. After
    /// <see cref="Silence"/> the sound comes back over 5 ms. When this fails the output is closed. Only after <see cref="AudioOutputError.DeviceInUse"/>,
    /// <see cref="AudioOutputError.ExclusiveRefused"/> and <see cref="AudioOutputError.NotShared"/> it can still go on from where it was, with another call.
    /// </summary>
    AudioOutputResult Reopen(AudioDevice? device = null, int sampleRate = 0, bool isExclusive = false);

    /// <summary>
    /// It was opened on the default device, but the system has another one now, or has moved the stream to a device with
    /// another rate. It then needs a <see cref="Reopen"/>: a rate is never converted behind Kitara's back, so until then it can be silent.
    /// </summary>
    bool HasDefaultMoved { get; }

    /// <summary>
    /// The open device was lost or has failed, and takes no more frames. Lets a handler of <see cref="DeviceLost"/> or <see cref="Error"/>
    /// that runs later tell whether that is still current.
    /// </summary>
    bool HasFailed { get; }

    /// <summary>
    /// Changes as long as a started device asks for frames, also while it holds: a device for which this stands still is as good as lost,
    /// which not every system reports. Negative for an output that has no time of its own.
    /// </summary>
    long Ticks { get; }

    /// <summary>The format of the open output; default while closed.</summary>
    AudioFormat Format { get; }

    AudioOutputResult Start();

    AudioOutputResult Stop();

    void Close();

    /// <summary>Copies as many whole frames as fit into the deck (1 s, or as <see cref="ResizeDeck"/> said); never blocks.</summary>
    /// <returns>Frames accepted.</returns>
    int Write(ReadOnlySpan<float> interleavedFrames, int deck);

    /// <summary>
    /// Drops every frame written to the deck so far and puts <paramref name="replacement"/> in their place, in one
    /// step for the consumer: while running, its next read finds the replacement and not an empty deck.
    /// Frames written after the flush follow it.
    /// </summary>
    /// <param name="replacement">Interleaved frames; 100 ms of them fit even when the deck is full.</param>
    /// <returns>Frames of <paramref name="replacement"/> accepted.</returns>
    int Flush(ReadOnlySpan<float> replacement, int deck);

    /// <summary>
    /// Producer call: changes how much the deck holds, which is 1 s after <see cref="Open"/> and <see cref="Reopen"/>. What it holds plays on without
    /// a gap, also while the output runs. It allocates memory.
    /// </summary>
    /// <returns>False when the deck holds more than that: it takes nothing more from here on but a flush, and keeps its memory until this is called again later. True as well when there
    /// is not enough memory; the deck then stays as it was.</returns>
    bool ResizeDeck(TimeSpan length, int deck);

    /// <summary>
    /// Sets the gain on everything the output plays, 0 (silent) to 1 (unchanged, as at first). It acts
    /// behind the decks, so it is heard at once, and glides there within 5 ms so it does not click. It
    /// stays when the output is closed and opened again. Any thread may call it, but not during Dispose.
    /// </summary>
    void SetVolume(double gain);

    /// <summary>
    /// Sets the equaliser of one deck; null is off, as at first. It acts on the frames of that deck before the two are
    /// mixed, and behind the decks, so it is heard at once; a change glides within 5 ms so it does not
    /// click. Off or flat, it leaves the samples exactly as they are. While it acts, what would be above full scale
    /// is cut off there. A band from nine tenths of half the sample rate up has no filter. It stays when the
    /// output is closed and opened again. Any thread may call it, but not during Dispose.
    /// </summary>
    void SetEqualiser(EqualiserCurve? curve, int deck);

    /// <summary>
    /// Fades everything the output plays down to silence, from the level it has reached, and then holds:
    /// the output runs on but takes no more frames until <see cref="FadeIn"/>. It drops fast and then
    /// tails off: the gain is 1 − ln(p) / ln(100), with p the per cent of the time gone by, from 1 to
    /// 100. Zero, like all up to 5 ms, is a straight ramp of 5 ms. A fade out under way is never made
    /// longer. It acts behind the decks, beside the volume. A stopped output holds at once.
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
    /// The consumer's place in the stream of frames written to the deck since <see cref="Open"/>: every frame
    /// written before it has been played or dropped by a flush. Once a flush has been applied, the
    /// frames written after it start at the number of frames written before it, so a producer that
    /// counts what it writes can tell where the consumer is in what follows the flush.
    /// </summary>
    long ReadPosition(int deck);

    /// <summary>
    /// Producer call: no frames follow until the next <see cref="Write"/>, so the silence after the
    /// last frame is not counted in <see cref="UnderrunFrames"/>. A write or a flush ends that state.
    /// </summary>
    /// <param name="deck">The deck whose stream it is.</param>
    /// <param name="isComplete">It is the end of the file, where the other deck may join; false when the stream only breaks off here: its last 5 ms then fall to silence, so that it doesn't click.</param>
    void MarkEndOfStream(int deck, bool isComplete = true);

    /// <summary>
    /// Whether the other deck follows the playing one, from its first frame, directly after the last frame
    /// of its complete stream, or with the next read if that is over already. It happens once: from then on
    /// the other deck plays, and nothing joins it until this is called again. Not while a fade out holds.
    /// </summary>
    /// <returns>The deck that plays: another than before means that it has joined, so taking that back came too late.</returns>
    int SetJoin(bool joins);

    /// <summary>
    /// As <see cref="SetJoin"/> with true, but the other deck starts when the playing one is at <paramref name="start"/>
    /// (as of <see cref="ReadPosition"/>), or with the next read if it is past that. From then on that is the
    /// playing deck, and the old one is heard beside it while its gain falls to 0 in a straight line over what is left of
    /// the <paramref name="frames"/> after the start, or of its stream if that ends sooner. The new one's gain
    /// rises to 1 in a straight line. Whenever the two add up to more than 1, both are divided by their sum. Neither line
    /// takes less than 5 ms. A stream that is over before the start is joined at its end, without any fade.
    /// Not while a join is set already: take that back first.
    /// </summary>
    int SetOverlappingJoin(long start, int frames, int fadeInFrames);

    /// <summary>Two decks are heard together; until that is over, the one that does not play is not free.</summary>
    bool IsOverlapping { get; }

    /// <summary>Cuts an overlap under way short: the old deck falls silent within 5 ms, without a click. Does nothing without one.</summary>
    void EndOverlap();

    /// <summary>
    /// Plays <paramref name="deck"/> from the next read on, whatever is left in the other, with no join, and neither an overlap
    /// nor a fade in that was under way. Opened, an output plays deck 0.
    /// </summary>
    void PlayDeck(int deck);

    /// <summary>The deck that plays.</summary>
    int PlayingDeck { get; }

    /// <summary>
    /// Silent frames the device played, other than in a hold, because a deck that is heard ran dry while frames were expected, since
    /// the output was opened. A capture output never underruns: its consumer waits for the producer.
    /// </summary>
    long UnderrunFrames { get; }

    /// <summary>The device stopped without being asked to.</summary>
    event EventHandler<AudioOutputErrorEventArgs>? DeviceLost;

    /// <summary>
    /// The system may have another default device: see <see cref="HasDefaultMoved"/>. Sometimes raised without need, and several times
    /// for one change. Where the system tells nobody (ALSA without a sound server) it never is.
    /// </summary>
    event EventHandler? DefaultDeviceChanged;

    /// <summary>The backend reported an error while running.</summary>
    event EventHandler<AudioOutputErrorEventArgs>? Error;
}
