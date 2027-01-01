using Kitara.Audio;

namespace Kitara.Playback;

/// <summary>
/// Playback's player: plays one file, and lets a next one follow it without a gap or in a crossfade.
/// Every command is queued to Playback's own thread and returns at once; every change is raised as
/// <see cref="Changed"/> on that thread, carrying an immutable snapshot. While playing, position
/// updates are raised about 10 times a second. A pause, a stop and a replaced file are heard fading
/// out (<see cref="SetSmoothFades"/>), and a seek is heard as a cut of a few milliseconds, but the
/// snapshot shows what was asked for from the start, and commands meanwhile act on that.
/// </summary>
public interface IPlayer : IDisposable
{
    /// <summary>The latest snapshot (the one most recently raised).</summary>
    PlayerSnapshot Current { get; }

    /// <summary>Raised on Playback's own thread with the new snapshot.</summary>
    event EventHandler<PlayerSnapshot>? Changed;

    /// <summary>
    /// Opens <paramref name="path"/>, replacing any open file, and starts playing it, after the fade out
    /// of a file that still plays. With a <paramref name="crossfade"/> it starts beside that one instead, which goes on until then and
    /// fades out over the period, or over what is left of it. What is still heard of a file before that is then cut first, so there are never
    /// more than two. Completes, without waiting for any of this, once
    /// the open has succeeded or failed; a failure leaves the player stopped with the error in the
    /// snapshot. Never throws for a bad file. A disk that hangs holds up neither this nor anything else: the file is then the playing one all the same, of unknown length, and
    /// starts when the disk gives it, or fails then.
    /// </summary>
    /// <param name="crossfade">How the two overlap; null for not at all. It does not count when nothing plays, or what plays is fading out already.</param>
    /// <param name="equaliser">The file's own, which it has from its first sample on, also when it starts again; null for none. What still sounds of another file keeps the one of that.</param>
    /// <returns>The snapshot the open led to.</returns>
    Task<PlayerSnapshot> OpenAsync(string path, Crossfade? crossfade = null, IFileEqualiser? equaliser = null);

    /// <summary>
    /// Opens <paramref name="path"/>, replacing any open file, and pauses at <paramref name="position"/>
    /// without playing any of it. Stopped instead when nothing of the file is before or after that
    /// position. Without an output that works it is paused there all the same (<see cref="PlayerSnapshot.OutputLoss"/>), and <see cref="Play"/> looks for one. So it is when its disk hangs, with nothing said of that. Completes, and fails, as <see cref="OpenAsync"/> does.
    /// </summary>
    /// <param name="equaliser">As for <see cref="OpenAsync"/>.</param>
    /// <returns>The snapshot the open led to.</returns>
    Task<PlayerSnapshot> OpenPausedAsync(string path, TimeSpan position, IFileEqualiser? equaliser = null);

    /// <summary>Resumes when paused; restarts from the start when stopped with a file.</summary>
    void Play();

    /// <summary>Pauses when playing. The position is raised again when the fade out ends: playback resumes there.</summary>
    void Pause();

    /// <summary>Pauses when playing, plays otherwise.</summary>
    void TogglePlayPause();

    /// <summary>Stops and returns to the start of the file (stopped at 0); the next play starts there.</summary>
    void Stop();

    /// <summary>
    /// Moves to <paramref name="position"/> (clamped to the track; only below when its length is unknown) while playing or paused, keeping
    /// the state: paused stays paused. It is there at once; when the disk hangs, it is silent until that gives the place. Ignored while stopped or with no file.
    /// </summary>
    void Seek(TimeSpan position);

    /// <summary>
    /// Opens <paramref name="path"/> while the open file goes on, so that it follows directly after the last
    /// sample of that, without another command. From its first sample on it is the open file: a snapshot with
    /// it and a higher <see cref="PlayerSnapshot.JoinCount"/> is raised, and none says that the one before ended. When that
    /// ends before this one is ready, this one starts late. Replaces a next file asked for before, also one that
    /// is held: this one is not, and starts as soon as it is ready when the open file has ended meanwhile.
    /// Opening another file, a stop and a failure discard it; a pause and a seek keep it. With a <paramref name="crossfade"/> it
    /// starts that much before the open file ends, by the length that this is known to have, or at once if it is late
    /// for that; the open file then fades out while the snapshot is of the next one already.
    /// </summary>
    /// <param name="crossfade">How the two overlap; null for not at all.</param>
    /// <param name="equaliser">As for <see cref="OpenAsync"/>.</param>
    /// <returns>Why it cannot open; null once it can follow, or when it is of no interest any more.</returns>
    Task<PlayerError?> PrepareNextAsync(string path, Crossfade? crossfade = null, IFileEqualiser? equaliser = null);

    /// <summary>
    /// Keeps the next file from starting while the caller finds out whether it is still the one to follow.
    /// If the open file ends meanwhile, the player waits for one of three: <see cref="LetNextStart"/> when it is,
    /// <see cref="PrepareNextAsync"/> when another follows, <see cref="DiscardNext"/> when none does.
    /// </summary>
    /// <returns>The snapshot by which nothing starts by itself any more: of the next file when it had started already.</returns>
    Task<PlayerSnapshot> HoldNextAsync();

    /// <summary>The next file is still the one to follow, after <see cref="HoldNextAsync"/>.</summary>
    /// <param name="crossfade">How it follows, which may be another way than it was prepared for.</param>
    void LetNextStart(Crossfade? crossfade = null);

    /// <summary>Discards the next file: the player stops where the open one ends. Does nothing when it has started already.</summary>
    void DiscardNext();

    /// <summary>
    /// Sets the gain on everything that plays, 0 (silent) to 1 (unchanged, as at first). Unlike the
    /// other commands it is not queued: it is heard at once, whatever the player is busy with. Any thread may call it, but not during Dispose.
    /// </summary>
    void SetVolume(double gain);

    /// <summary>
    /// The curve of an equaliser given with a file may have changed. As the volume, this is not queued: a new curve is heard at
    /// once, without a click. Any thread may call it, but not during Dispose.
    /// </summary>
    void UpdateEqualiser();

    /// <summary>
    /// Whether pause, stop and another file opened while one plays fade out what is heard over half a
    /// second, and resuming fades in over a quarter (on at first). Off, they act at once, or for stop and
    /// resume nearly so, still without a click. Holds from the next command on. Any thread may call it.
    /// </summary>
    void SetSmoothFades(bool on);

    /// <summary>
    /// Chooses the output device; null, as at first, for the system's default one, which is then followed when it changes. What plays goes on there
    /// from the same position after a short gap, and what is paused stays paused. Every start of playback looks for the
    /// device by its identifier, then by its name, and plays on the default one while it is missing
    /// (<see cref="PlayerSnapshot.MissingDevice"/>).
    /// The choice stays. When the chosen device is lost while it plays, playback pauses where it is (<see cref="PlayerSnapshot.OutputLoss"/>) and stays paused; Play
    /// then tries that device first. A chosen device that is there but can't be opened stops what plays, with an error; what is paused stays paused at its place,
    /// with the reason in the same property, also when Play finds that out. When the default one is lost, playback goes on with the one that takes its place, and pauses only if there is none within
    /// two seconds. Any thread may call it, but not during Dispose.
    /// </summary>
    /// <param name="isExclusive">
    /// As <see cref="IAudioEngine.OutputIsExclusive"/>. Other programs can't use the device from the start of playback until it stops, also not while it is
    /// paused. A next file for which the device has to change its rate starts after a short gap, and never overlaps the one before.
    /// When another program uses the device, or it doesn't allow this, it plays in shared mode (<see cref="PlayerSnapshot.SharedFallback"/>). That is tried again by a start
    /// after <see cref="Stop"/>, after a failure of the output or by <see cref="Play"/> after the end of a file, when another device or mode is chosen, and when the device was lost. A file
    /// opened after one that ended or failed goes on in shared mode.
    /// </param>
    /// <param name="fixedRate">
    /// As <see cref="IAudioEngine.FixedRate"/>. Another one alone opens the device again only when what plays has to have another rate, from the same position. That is no
    /// start: while it plays in shared mode instead, nothing changes, and exclusive mode is not tried again.
    /// </param>
    void SetOutputDevice(AudioDevice? device, bool isExclusive = false, FixedRate? fixedRate = null);

    /// <summary>
    /// How much of each file is read ahead of what is heard, for a slow disk or network: 1 s, as at first, or more. Playback starts as soon as before, and all that acts on the sound acts as fast. What
    /// plays goes on without a gap when this changes, and the device is not opened again. Any thread may call it, but not during Dispose.
    /// </summary>
    void SetBufferLength(TimeSpan length);

    /// <summary>As <see cref="IAudioEngine.BeginToClose"/>: it takes commands until Dispose, but disks that hang hold it up no longer than once more. Any thread may call it, but not after Dispose.</summary>
    void BeginToClose();
}
