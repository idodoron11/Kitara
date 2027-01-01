using Kitara.Audio;
using Kitara.Library;

namespace Kitara.Playback;

/// <summary>
/// What Kitara plays: the <b>Now Playing list</b> and the transport over it. It alone tells the
/// single-file player which file to open, so everything that plays or shows what plays goes through
/// it. Every command is queued to Now Playing's own thread and returns at once; every change is
/// raised as <see cref="Changed"/> on that thread, carrying an immutable snapshot. Whatever starts an
/// <b>Entry</b> passes over those whose file is missing, <b>Not accessible</b> or fails to open
/// (<see cref="NowPlayingSnapshot.PassedOver"/>), and stops when none is left. The list comes back
/// from the last session first, before any command runs, as the <see cref="StartUpMode"/> says. Every
/// change of it is saved in the open <b>Library</b>, and so is where playback is: when it starts,
/// pauses or stops and every 5 s in between, so little is lost when Kitara ends without closing.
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
    /// another than the <b>Track</b> that plays now if it can (with shuffle on, the first of the new random order). Does nothing when the Library has none
    /// of them. Completes once one plays or all failed to.
    /// </summary>
    /// <param name="tracks">Read later on another thread: do not change it after the call.</param>
    Task PlayRandomAsync(IReadOnlyList<TrackId> tracks);

    /// <summary>
    /// Replaces the list with <paramref name="tracks"/>, put in random order once as the
    /// <see cref="SetShuffleSettings"/> say, and plays it. Shuffle itself stays on or off. Does nothing
    /// when the <b>Library</b> has none of them. Completes once one plays or all failed to.
    /// </summary>
    /// <param name="tracks">Read later on another thread: do not change it after the call.</param>
    /// <param name="first">The place in <paramref name="tracks"/> of the one to begin with, followed by the rest of its album or sequence if those stay together; null for a random one.</param>
    Task PlayShuffledAsync(IReadOnlyList<TrackId> tracks, int? first = null);

    /// <summary>As <see cref="PlayShuffledAsync"/>, with every <b>Track</b> in the <b>Library</b>'s music.</summary>
    Task PlayLibraryShuffledAsync();

    /// <summary>
    /// Replaces the list with the one file at <paramref name="path"/> and plays it, without adding it
    /// to the Library. Completes once it plays or failed to.
    /// </summary>
    Task PlayFileAsync(string path);

    /// <summary>
    /// Adds <paramref name="tracks"/>, in their order, as <b>Queued entries</b> after the playing
    /// Entry and everything queued since it started; with shuffle on, after everything queued. <b>Tracks</b> the <b>Library</b> no longer has are
    /// left out; those already in the list are added again. Nothing starts by itself. Completes once they are in the list.
    /// </summary>
    /// <param name="tracks">Read later on another thread: do not change it after the call.</param>
    Task QueueNextAsync(IReadOnlyList<TrackId> tracks);

    /// <summary>
    /// Adds <paramref name="tracks"/> as <b>Queued entries</b> directly after the playing Entry and
    /// starts the first of them that can play; what was queued plays after them. Otherwise as
    /// <see cref="QueueNextAsync"/>.
    /// </summary>
    Task QueueNextAndPlayAsync(IReadOnlyList<TrackId> tracks);

    /// <summary>
    /// Adds <paramref name="tracks"/>, in their order, at the end of the list. They are ordinary
    /// Entries, not Queued ones; with shuffle on, they play after all others. Otherwise as <see cref="QueueNextAsync"/>.
    /// </summary>
    Task QueueLastAsync(IReadOnlyList<TrackId> tracks);

    /// <summary>
    /// Adds the whole album of <paramref name="track"/>, by disc and track number, as <b>Queued
    /// entries</b>. When nothing is queued and shuffle is off, the Entries that follow the playing one on its own album
    /// play first: they become Queued entries before it, where they are. Otherwise the album goes
    /// where <see cref="QueueNextAsync"/> puts Tracks. Does nothing for a Track without an album.
    /// </summary>
    Task QueueAlbumNextAsync(TrackId track);

    /// <summary>
    /// Starts <paramref name="entry"/>; when it cannot play, the next that can. The <b>Queued entries</b>
    /// before it are used up, and all of them when it is not queued. An Entry that is not in the list is ignored.
    /// </summary>
    void PlayEntry(EntryId entry);

    /// <summary>
    /// Has <paramref name="track"/>, which the user selected, play when the playing <b>Entry</b> ends
    /// and with <see cref="Next"/>: once, after the <b>Queued entries</b> and not while
    /// <see cref="RepeatMode.One"/> repeats. The list goes on from its first Entry of the Track; without
    /// one the Track is added at the end. A new list or a jump in it withdraws the selection, and so
    /// does null. The playing Track is ignored.
    /// </summary>
    void FollowCursor(TrackId? track);

    /// <summary>
    /// Keeps only <paramref name="count"/> <b>Played entries</b>: as each Entry starts, and at once, the
    /// older ones leave the list, except those still queued. While <see cref="RepeatMode.All"/> repeats
    /// the list none leave, as they play again. 0, as at first, keeps them all.
    /// </summary>
    void SetKeepPlayed(int count);

    /// <summary>
    /// Starts the next <b>Entry</b> that can play; does nothing when there is none after the playing
    /// one, and stops when there is but none can play. With <see cref="RepeatMode.All"/> the first Entry
    /// follows the last; <see cref="RepeatMode.One"/> does not hold it back.
    /// With shuffle on, the next Entry is the next of the random order, and a new one follows it with <see cref="RepeatMode.All"/>.
    /// </summary>
    void Next();

    /// <summary>
    /// Starts the playing Entry again when it plays and is past <see cref="NowPlaying.RestartThreshold"/>
    /// (<see cref="NowPlaying.RepeatOneRestartThreshold"/> with <see cref="RepeatMode.One"/>);
    /// otherwise (also while paused or stopped) starts the nearest earlier one that can play, with
    /// shuffle on the one that played before. Does nothing at the first Entry.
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
    /// Turns shuffle on or off (off at first); what plays now goes on. On, every other Entry plays once in random order,
    /// after the Queued entries and, with nothing queued, the rest of the playing album or sequence if those stay together.
    /// Off, the list goes on from the playing Entry.
    /// </summary>
    void SetShuffle(bool on);

    /// <summary>Sets how shuffle orders the list; with shuffle on, what is still to play is ordered again.</summary>
    void SetShuffleSettings(ShuffleSettings settings);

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
    /// Takes <paramref name="entries"/> out of the list. When the playing one is among them and plays
    /// or is paused, the next starts at once, or playback stops when there is none; while stopped the
    /// Entry before it is the playing one then (with <paramref name="inUpcoming"/> the one after it).
    /// </summary>
    /// <param name="inUpcoming">The user sees the <b>Upcoming entries</b> only.</param>
    void Remove(IReadOnlyCollection<EntryId> entries, bool inUpcoming = false);

    /// <summary>
    /// Moves <paramref name="entries"/>, together and in the order they have, to after
    /// <paramref name="after"/>, or to the start for null. With shuffle off they play where they are put,
    /// so one put among the <b>Queued entries</b> is queued too, and one put behind an ordinary Entry is
    /// not any more. The playing Entry plays on. Nothing happens when <paramref name="after"/> left the list.
    /// </summary>
    /// <param name="inUpcoming">
    /// Moves them in the order they play, which starts after the playing Entry, also with shuffle on;
    /// otherwise shuffle keeps its order.
    /// </param>
    void Move(IReadOnlyCollection<EntryId> entries, EntryId? after, bool inUpcoming = false);

    /// <summary>Makes <b>Queued entries</b> among <paramref name="entries"/> ordinary ones, where they are; with shuffle on they play after all others. It is not undone.</summary>
    void RemoveFromQueue(IReadOnlyCollection<EntryId> entries);

    /// <summary>
    /// Puts each of <paramref name="entries"/> on the <b>Skip list</b>, or takes it off when it is on it.
    /// Those on it stay in the list, but whatever moves on or back passes over them, and they are not
    /// queued any more. The playing Entry plays on, and <see cref="RepeatMode.One"/> and <see cref="Play"/>
    /// still start it again. <see cref="PlayEntry"/> takes the one it starts off. It is not undone.
    /// </summary>
    void ToggleSkip(IReadOnlyCollection<EntryId> entries);

    /// <summary>Takes every Entry out of the list. What plays or is paused goes on to its end.</summary>
    void Clear();

    /// <summary>Takes out all that are in the list before the first of <paramref name="entries"/>. Otherwise as <see cref="Clear"/>.</summary>
    void ClearBefore(IReadOnlyCollection<EntryId> entries);

    /// <summary>
    /// Brings the list back as it was before the user's last change
    /// (<see cref="NowPlayingSnapshot.LastChange"/>): one that added, moved, removed or replaced
    /// Entries. The playing Entry plays on, at its place in that list; when it is not in it, that of an
    /// Entry with the same file, and else outside it, and the list goes on from where it was. Entries that
    /// come back are not queued. A second time does nothing.
    /// </summary>
    void Undo();

    /// <summary>
    /// Resumes when paused; starts the playing Entry from its start when stopped (the first to play
    /// when there is none), or the one after it when playback stopped at its end because of
    /// <see cref="NowPlayingSnapshot.StopAfter"/>, also in the last session. What failed before is tried again.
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

    /// <summary>
    /// Sets the gain on everything that plays, 0 (silent) to 1 (unchanged, as at first). Unlike the
    /// other commands it is not queued: it is heard at once, whatever the list is busy with. Any thread may call it, but not during Dispose.
    /// </summary>
    void SetVolume(double gain);

    /// <summary>
    /// Sets how each <b>Track</b> gets its curve, null for off (as at first). It counts for what plays and for all that follows. Each has
    /// its own from its first sample, also while two overlap, and a file outside the <b>Library</b> by the genre in its tags. Off or flat, the samples are unchanged. As the
    /// volume, it is not queued: it is heard at once, without a click. Any thread may call it, but not during Dispose.
    /// </summary>
    void SetEqualiser(EqualiserChoice? choice);

    /// <summary>
    /// What the <b>Track</b> that plays or is paused says about its curve; null when none does. It follows <see cref="UseChosenCurve"/> at once, and
    /// <see cref="Changed"/> is raised after any other change of it.
    /// </summary>
    TrackEqualiser? PlayingEqualiser { get; }

    /// <summary>
    /// The user chose a curve: the playing Track has that one now, also when it has a preset of its own. The next to start has its own again, and so has the
    /// same one when it repeats. Not while the presets are chosen by genre. As <see cref="SetEqualiser"/>, it is not queued.
    /// </summary>
    void UseChosenCurve();

    /// <summary>
    /// Whether pause, stop and another <b>Entry</b> started while one plays fade out what is heard over half a
    /// second, and resuming fades in over a quarter (on at first). Off, they act at once, or for stop and
    /// resume nearly so, still without a click. Holds from the next command on. Any thread may call it.
    /// </summary>
    void SetSmoothFades(bool on);

    /// <summary>
    /// Chooses the output device; null, as at first, for the system's default one, which is then followed when it changes. What plays goes on there
    /// from the same position after a short gap, and what is paused stays paused. Every start of playback looks for the
    /// device by its identifier, then by its name, and plays on the default one while it is missing
    /// (<see cref="NowPlayingSnapshot.MissingDevice"/>).
    /// The choice stays. When the chosen device is lost while it plays, playback pauses where it is (<see cref="NowPlayingSnapshot.OutputLoss"/>) and stays paused; Play
    /// then tries that device first. A chosen device that is there but can't be opened stops what plays, with an error; what is paused stays paused at its place,
    /// with the reason in the same property, also when Play finds that out. When the default one is lost, playback goes on with the one that takes its place, and pauses only if there is none within
    /// two seconds. Any thread may call it, but not during Dispose.
    /// </summary>
    /// <param name="isExclusive">
    /// <b>Exclusive mode</b>, as <see cref="IAudioEngine.OutputIsExclusive"/>. Other programs can't use the device from the start of playback until it stops, also not
    /// while it is paused. A <b>Track</b> for which the device has to change its rate starts after a short gap, and never overlaps the one before.
    /// When another program uses the device, or it doesn't allow this, it plays in shared mode (<see cref="NowPlayingSnapshot.SharedFallback"/>) until playback next
    /// starts from stop, another device or mode is chosen, or the device was lost and is opened again: that tries it once more.
    /// </param>
    /// <param name="fixedRate">
    /// The rate at which every <b>Track</b> is sent to the device in <b>exclusive mode</b>, or only those with a higher one; null, as at first, for each one's own. <b>Tracks</b> sent at
    /// one rate join or overlap, whatever their own are. In shared mode it has no effect. Another one applies to what plays at once, from the same position.
    /// </param>
    void SetOutputDevice(AudioDevice? device, bool isExclusive = false, FixedRate? fixedRate = null);

    /// <summary>
    /// How much of each <b>Track</b> is read ahead of what is heard, for a slow disk or network: 1 s, as at first, or more. Playback starts as soon as before, and all that acts on the sound acts as fast. What
    /// plays goes on without a gap when this changes, and the device is not opened again. With more than 1 s the next Track is opened that much sooner too, so that its
    /// start is there also when the disk stalls around the end of the playing one. Any thread may call it, but not during Dispose.
    /// </summary>
    void SetBufferLength(TimeSpan length);

    /// <summary>
    /// Sets how an <b>Entry</b> that follows by itself overlaps the end of the one before; null, as at first, for not at
    /// all. It then is the playing Entry from the start of the overlap. A change counts for the playing Entry too, unless the
    /// next has started already. With <see cref="CrossfadeSettings.WhenSkipping"/> an Entry that the user starts overlaps the one that
    /// plays as well, unless one of the two is marked not to crossfade, the new one is too short for it, or both are the same file.
    /// </summary>
    void SetCrossfade(CrossfadeSettings? settings);
}
