namespace Kitara.Audio;

/// <summary>
/// Plays one file after another through an <see cref="IAudioOutput"/>: a producer thread for each decodes it with
/// Kitara's FFmpeg, resamples it to the output's rate (soxr when present, else swr) and writes
/// interleaved f32 frames into a deck of the output. While one file is open and plays, the next can be
/// prepared in the other deck: to take over when told to (<see cref="Prepare"/>), or to follow by itself,
/// from its first frame directly after the last of the open one (<see cref="PrepareNextAsync"/>).
/// </summary>
/// <remarks>
/// A call gives a disk only a moment. What a disk holds up longer is on its way: nothing waits for it, it is silent until it comes, and a later command, or
/// <see cref="Close"/>, makes it never come. So a seek holds from the moment it is asked for, and a file that is still to be opened is finished by <see cref="FinishOpening"/>.
/// <para>
/// The control calls (<see cref="Open"/>, <see cref="Prepare"/>, <see cref="PrepareNextAsync"/>, <see cref="JoinPrepared"/>,
/// <see cref="FinishOpening"/>, <see cref="HoldJoin"/>, <see cref="FollowJoin"/>, <see cref="DropPrepared"/>, <see cref="PrepareSeek"/>, <see cref="SwitchToPrepared"/>,
/// <see cref="EndCrossfadeAsync"/>, <see cref="CrossfadeToPrepared"/>,
/// <see cref="CanJoinPrepared"/>, <see cref="HasJoined"/>, <see cref="IsHeldUp"/>, <see cref="IsCrossfadeHeldUp"/>, <see cref="HasEnded"/>, <see cref="OutputDevice"/>, <see cref="OutputIsExclusive"/>, <see cref="FixedRate"/>, <see cref="NeedsOtherRate"/>, <see cref="BufferLength"/>,
/// <see cref="ExclusiveDenial"/>, <see cref="TryExclusiveAgain"/>, <see cref="MissingDevice"/>, <see cref="HasMissingDeviceReturned"/>, <see cref="IsOutputDeviceGone"/>, <see cref="ReopenOutput"/>, <see cref="HasDefaultDeviceMoved"/>,
/// <see cref="Play"/>, <see cref="FadeOut"/>, <see cref="Pause"/>, <see cref="Seek"/>, <see cref="Close"/>, <see cref="IDisposable.Dispose"/>)
/// come from one thread at a time (Playback's own thread).
/// <see cref="Position"/>, <see cref="IsFadedOut"/>, <see cref="HasOutputFailed"/> and <see cref="OutputTicks"/> may be read, and <see cref="SetVolume"/>, <see cref="UpdateEqualiser"/>, <see cref="BeginToClose"/> and <see cref="StopWaiting"/> called, from any thread.
/// <see cref="Ended"/>, <see cref="Joined"/>, <see cref="FadedOut"/>, <see cref="DurationChanged"/>, <see cref="DefaultDeviceChanged"/> and <see cref="Failed"/>
/// are raised on Audio's own threads (a producer or the output's notification thread).
/// </para>
/// </remarks>
public interface IAudioEngine : IDisposable
{
    /// <summary>
    /// Closes any open file, without waiting for a disk that holds that up, then opens <paramref name="path"/> and the output, and fills its deck. Does not start: call <see cref="Play"/>. Never throws for a bad file.
    /// </summary>
    /// <param name="equaliser">The file's own, which it has from its first frame, whatever plays beside it; null for none.</param>
    /// <returns>Also <see cref="AudioOpenResult.IsOnItsWay"/>: nothing is open until <see cref="FinishOpening"/> says so.</returns>
    AudioOpenResult Open(string path, IFileEqualiser? equaliser = null);

    /// <summary>
    /// Opens <paramref name="path"/> and decodes its first frames while the open file goes on, so that
    /// <see cref="SwitchToPrepared"/> can start it without a wait. Replaces a file prepared before, and
    /// has no effect on what plays when it fails. From here on <see cref="DurationChanged"/> is about
    /// this file; everything else stays about the open one until the switch.
    /// </summary>
    /// <param name="equaliser">As for <see cref="Open"/>.</param>
    /// <returns>Also <see cref="AudioOpenResult.IsOnItsWay"/>: nothing is prepared until <see cref="FinishOpening"/> says so.</returns>
    /// <exception cref="InvalidOperationException">No file is open.</exception>
    AudioOpenResult Prepare(string path, IFileEqualiser? equaliser = null);

    /// <summary>
    /// Goes on with the <see cref="Open"/> or <see cref="Prepare"/> that a disk holds up, if the file is there by now, and says what became of it; without waiting for that disk.
    /// Another <see cref="Open"/>, <see cref="Prepare"/> or <see cref="PrepareNextAsync"/>, <see cref="DropPrepared"/> and <see cref="Close"/> give it up.
    /// </summary>
    /// <returns>The result, or still <see cref="AudioOpenResult.IsOnItsWay"/>.</returns>
    /// <exception cref="InvalidOperationException">Nothing is on its way.</exception>
    AudioOpenResult FinishOpening();

    /// <summary>
    /// Opens <paramref name="path"/> and decodes its first frames on a thread of its own, so that a slow
    /// disk holds up nothing. Once that has succeeded, <see cref="JoinPrepared"/> lets it follow the open
    /// file. Replaces a file prepared before. Whatever it does, the open file isn't touched. While the one before
    /// that is still heard in a crossfade, it is ready only once that is silent, so never more than two are heard.
    /// </summary>
    /// <param name="equaliser">As for <see cref="Open"/>. Directly after the last frame of the open file it glides there from that one's curve, within 5 ms.</param>
    /// <returns>Completes on that thread, also when another file is prepared or the open one closes first; the result is of no interest then.</returns>
    /// <exception cref="InvalidOperationException">No file is open.</exception>
    Task<AudioOpenResult> PrepareNextAsync(string path, IFileEqualiser? equaliser = null);

    /// <summary>
    /// From now on the file of <see cref="PrepareNextAsync"/> starts by itself where the open one ends, or at
    /// once if that has ended already: <see cref="Joined"/> follows, and no <see cref="Ended"/>. A file that
    /// breaks off or fails has no end to join at. With a crossfade it starts before that end, by the length that the open
    /// file is known to have, or at once if it is late for that: <see cref="Joined"/> follows then, while the open one fades out.
    /// Without a length, or when the file is over before, it follows at the end. Asked for again, the last way counts.
    /// </summary>
    /// <param name="crossfade">How the two overlap; null for not at all.</param>
    /// <exception cref="InvalidOperationException">Nothing is prepared, or not <see cref="CanJoinPrepared"/>.</exception>
    void JoinPrepared(Crossfade? crossfade = null);

    /// <summary>
    /// False when the prepared file can't start beside or directly after the open one, since the output, open exclusively, has to change its rate for it:
    /// then the open one ends (<see cref="Ended"/>), and <see cref="SwitchToPrepared"/> goes on with it after a short gap.
    /// </summary>
    bool CanJoinPrepared { get; }

    /// <summary>
    /// Keeps the prepared file from starting by itself, until <see cref="JoinPrepared"/>. True as well when
    /// none was to; false when it has started already, and <see cref="FollowJoin"/> is due.
    /// </summary>
    bool HoldJoin();

    /// <summary>The prepared file plays, but until <see cref="FollowJoin"/> the one before it still is the open one.</summary>
    bool HasJoined { get; }

    /// <summary>
    /// Makes a file that has joined the open one, which everything is about from then on, and closes the one before,
    /// in a crossfade once that is silent.
    /// </summary>
    /// <returns>That file, with its exact length if that was counted meanwhile; null when none has joined.</returns>
    AudioFileInfo? FollowJoin();

    /// <summary>Closes the prepared file, unless it has started already.</summary>
    void DropPrepared();

    /// <summary>
    /// As <see cref="Prepare"/>, for another position in the open file: finds it and decodes its first
    /// frames while what is buffered still plays, so that a slow disk is not heard. One that is slower still is heard as silence after <see cref="SwitchToPrepared"/>.
    /// Nothing more is decoded of the old place. A file that waits to follow stays prepared, but is held
    /// back (<see cref="HoldJoin"/>). Does nothing while no file is open. A failure is raised as <see cref="Failed"/>.
    /// </summary>
    void PrepareSeek(TimeSpan position);

    /// <summary>
    /// Ends a crossfade under way, without the rest of the file before. Goes to the prepared position; or without one puts the prepared file, at its start, in the place of
    /// the open one, which it closes, whatever is left of that. The output goes on as it was: playing, faded
    /// out, or stopped. Only when the prepared file needs another rate (<see cref="CanJoinPrepared"/>) is it stopped then: what it took before is played
    /// to its end, it is opened again at that rate, and <see cref="Play"/> starts the file.
    /// </summary>
    /// <returns>Why there is no output now; every file is closed then.</returns>
    /// <exception cref="InvalidOperationException">Nothing is prepared.</exception>
    AudioError SwitchToPrepared();

    /// <summary>
    /// Cuts a crossfade under way short: the file before the open one falls silent within 5 ms, without a click, also when the disk
    /// is slow to give more of it, and closes. The open one goes on.
    /// Only while the output plays: else nothing falls silent, and it does not complete before <see cref="SwitchToPrepared"/> or <see cref="Close"/>.
    /// </summary>
    /// <returns>Completes, on any thread, once another file can take its place; at once when nothing is heard beside the open one.</returns>
    Task EndCrossfadeAsync();

    /// <summary>The open file is to be heard, but its disk holds up the place asked for: it is silent until that comes.</summary>
    bool IsHeldUp { get; }

    /// <summary>
    /// Whether a crossfade stands still, because the file before the open one has nothing left to play and its next frames are late. The two keep in step,
    /// so the open one waits too, however good its own disk is, until <see cref="EndCrossfadeAsync"/>.
    /// </summary>
    bool IsCrossfadeHeldUp { get; }

    /// <summary>
    /// Starts the file of <see cref="Prepare"/> beside the open one, wherever that is, which fades out over the period, or over
    /// what is left of it if that is less: <see cref="Joined"/> follows, and <see cref="FollowJoin"/> is due then. When the open one is over it starts whole.
    /// Until it has started, <see cref="HoldJoin"/> takes this back.
    /// </summary>
    /// <exception cref="InvalidOperationException">Nothing is prepared, not <see cref="CanJoinPrepared"/>, or a file before the open one is still heard: <see cref="EndCrossfadeAsync"/> comes first.</exception>
    void CrossfadeToPrepared(Crossfade crossfade);

    /// <summary>
    /// Starts or resumes the output, or turns a <see cref="FadeOut"/> around: up to full level in a
    /// straight line, which takes <paramref name="fadeIn"/> from silence and less from a level already
    /// reached. Zero, for the start of a file, is full level at once.
    /// </summary>
    AudioError Play(TimeSpan fadeIn = default);

    /// <summary>
    /// Fades what plays down to silence, from the level it has reached, and holds it there:
    /// <see cref="FadedOut"/> follows, and <see cref="Position"/> stays until <see cref="Play"/>. Zero
    /// is a ramp of 5 ms. A fade out under way is never made longer.
    /// </summary>
    void FadeOut(TimeSpan length);

    /// <summary>Whether the last <see cref="FadeOut"/> has reached silence. Lets a handler of <see cref="FadedOut"/> that runs later tell whether that is still current.</summary>
    bool IsFadedOut { get; }

    /// <summary>Stops the output at once where it is; the decks keep their frames, so <see cref="Play"/> resumes.</summary>
    AudioError Pause();

    /// <summary>
    /// Moves playback to <paramref name="position"/>, sample-exact, and keeps the output's state
    /// (a paused output stays paused). Frames already queued are flushed from the consumer side,
    /// so none of them play after the seek. A position past the end ends the file
    /// (<see cref="Ended"/>). A file that waits to follow is held back. Does nothing while no file is open. While it sounds this is a hard change:
    /// <see cref="PrepareSeek"/> leaves room for a fade.
    /// </summary>
    void Seek(TimeSpan position);

    /// <summary>
    /// The chosen output device, as it was saved; null, as at first, for the system's default one. <see cref="Open"/> looks for it by its
    /// identifier and then by its name, and what is open goes to it with <see cref="ReopenOutput"/>.
    /// </summary>
    AudioDevice? OutputDevice { get; set; }

    /// <summary>
    /// Whether the chosen device is to be opened exclusively: at the rate of the file, so that nothing is resampled, unless the device refuses that rate or there is a <see cref="FixedRate"/>. Off, as
    /// at first, the default device, one that plays in place of a missing one, and a system that doesn't offer it: shared mode. So it is also when another program
    /// uses the device or the device doesn't allow it (<see cref="ExclusiveDenial"/>). Holds from the next
    /// <see cref="Open"/> or <see cref="ReopenOutput"/> on.
    /// </summary>
    bool OutputIsExclusive { get; set; }

    /// <summary>
    /// The rate at which files are sent to a device that is open exclusively; null, as at first, for their own. In shared mode it has no effect. A rate that
    /// the device refuses gives way to its own, as that of a file does. It holds for the prepared file at once, which is held back (<see cref="HoldJoin"/>), and for the open one
    /// with <see cref="ReopenOutput"/>, if that <see cref="NeedsOtherRate"/>.
    /// </summary>
    FixedRate? FixedRate { get; set; }

    /// <summary>The open file is to be sent at another rate than the output runs at, since <see cref="FixedRate"/> was set: <see cref="ReopenOutput"/> is due.</summary>
    bool NeedsOtherRate { get; }

    /// <summary>
    /// Why the chosen device plays in shared mode although <see cref="OutputIsExclusive"/>; null when it doesn't. Every <see cref="Open"/>, <see cref="ReopenOutput"/>
    /// and <see cref="SwitchToPrepared"/> then stays in shared mode, until <see cref="TryExclusiveAgain"/> or until <see cref="OutputDevice"/> or
    /// <see cref="OutputIsExclusive"/> is set.
    /// </summary>
    ExclusiveDenial? ExclusiveDenial { get; }

    /// <summary>The next time that the output is opened, <see cref="OutputIsExclusive"/> counts again, whatever the device said before.</summary>
    void TryExclusiveAgain();

    /// <summary>
    /// The engine is to be closed soon, but may still be asked for something. From here on all its waits for disks that hang last together no longer than one
    /// did before; only the last, for the threads that read, has that limit once more. Disks that work are waited for as ever.
    /// </summary>
    void BeginToClose();

    /// <summary>
    /// The engine is about to be closed for good. A device that is in use although only the engine itself had it a moment ago is asked again for up to 0.2 s: from here on
    /// it isn't, so nothing holds the closing up. Any thread may call it, but not after Dispose.
    /// </summary>
    void StopWaiting();

    /// <summary>The chosen device when the output was opened last and it wasn't there, so that the default one plays; else null. So it is also
    /// for one that can't be had exclusively now, when shared mode has no device that is known to be the same: the reason (<see cref="ExclusiveDenial"/>) is then not given.</summary>
    AudioDevice? MissingDevice { get; }

    /// <summary>
    /// How much of each file is read ahead of what is heard: 1 s, as at first, or more, so that a slow disk or network is not heard. A file starts all the same as soon as
    /// its first second is there, or its first 100 ms while another is open. A change doesn't touch what plays: the output is not opened again. More is read from then on;
    /// less, once what was read ahead has been heard. What acts on the sound acts as fast with any length.
    /// </summary>
    TimeSpan BufferLength { get; set; }

    /// <summary>
    /// Goes on with the device that <see cref="OutputDevice"/> now says, as <see cref="OutputIsExclusive"/> says, from the same position, with a short gap: playing, paused,
    /// or in the middle of a fade or a crossfade. A file that waits to follow stays prepared, but is held back
    /// (<see cref="HoldJoin"/>), and so is one that was to fade in now. Does nothing while no file is open.
    /// </summary>
    /// <returns>Why there is no output now; the file is closed then.</returns>
    AudioError ReopenOutput();

    /// <summary>The default device plays, and the system has another one now: <see cref="ReopenOutput"/> is due.</summary>
    bool HasDefaultDeviceMoved { get; }

    /// <summary>The <see cref="MissingDevice"/> is there again. One that only shared mode doesn't have counts as such after <see cref="TryExclusiveAgain"/>. It asks the system, which can take a while.</summary>
    bool HasMissingDeviceReturned { get; }

    /// <summary>The open output device was lost or has failed. Lets a handler of <see cref="Failed"/> that runs later tell whether that is still current.</summary>
    bool HasOutputFailed { get; }

    /// <summary>
    /// The chosen <see cref="OutputDevice"/> isn't there, or the system doesn't say which devices are. False for the default one. It asks the
    /// system, which can take a while.
    /// </summary>
    bool IsOutputDeviceGone { get; }

    /// <summary>
    /// Changes about every 10 ms as long as a started output asks for frames, also while it is faded out: when this stands still, the output is as good as
    /// lost, which not every system reports. Negative for an output that has no time of its own.
    /// </summary>
    long OutputTicks { get; }

    /// <summary>
    /// Sets the gain on everything that plays, 0 (silent) to 1 (unchanged, as at first), for this file
    /// and those after it. It is heard at once, without a click. Any thread may call it, but not during Dispose.
    /// </summary>
    void SetVolume(double gain);

    /// <summary>
    /// Asks the equaliser of every file that is heard, or prepared, for its curve again. A new one is heard at once, without a
    /// click; off or flat, the samples are unchanged. Any thread may call it, but not during Dispose.
    /// </summary>
    void UpdateEqualiser();

    /// <summary>
    /// Stops the producer and closes the output and the file, also those that were left while their disk held them up. When it returns, as when Dispose does,
    /// Audio has no file open any more, except one that a disk still holds up: a thread that plays nothing closes that as soon as it can. Not to be called from an event handler.
    /// </summary>
    void Close();

    /// <summary>Where playback is in the open file, from frames the output has actually consumed.</summary>
    TimeSpan Position { get; }

    /// <summary>
    /// True once <see cref="Ended"/> has been raised for the open file, until the next seek, open or
    /// close. Lets a handler that runs later tell whether that Ended is still current.
    /// </summary>
    bool HasEnded { get; }

    /// <summary>Every frame of the open file has been consumed by the output, none is to follow by itself, and nothing else is heard beside it any more.</summary>
    event EventHandler? Ended;

    /// <summary>The prepared file has started by itself; <see cref="FollowJoin"/> makes it the open one.</summary>
    event EventHandler? Joined;

    /// <summary>
    /// A <see cref="FadeOut"/> has reached silence. Raised once for each, also when the file ended or
    /// failed before; fewer times when several follow each other quickly.
    /// </summary>
    event EventHandler? FadedOut;

    /// <summary>The system may have another default device: see <see cref="HasDefaultDeviceMoved"/>. Raised on Audio's own thread, sometimes without need.</summary>
    event EventHandler? DefaultDeviceChanged;

    /// <summary>Playback failed after the file opened (decode error, device lost, output error). A decode error is raised once all that comes before it in the file has been heard.</summary>
    event EventHandler<AudioFailedEventArgs>? Failed;

    /// <summary>
    /// The open file with its exact length, once counted, when <see cref="AudioFileInfo.DurationEstimated"/>
    /// said Open could only estimate it. That of a file still to join comes with <see cref="FollowJoin"/>. Raised once, on a background thread, and never after the
    /// file was closed (or another opened).
    /// </summary>
    event EventHandler<AudioFileInfo>? DurationChanged;
}
