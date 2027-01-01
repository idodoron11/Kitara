using System.Collections.Concurrent;
using Kitara.Audio;
using Kitara.Fields;
using Kitara.Library;
using Microsoft.Extensions.Logging;

namespace Kitara.Playback;

/// <summary>
/// The product <see cref="INowPlaying"/>: runs the list's rules (<see cref="EntryList"/>) on its own
/// thread, over an <see cref="IPlayer"/> that plays the files and an <see cref="ILibrary"/> that
/// knows the <b>Tracks</b> and keeps the list across restarts. It owns neither; dispose it before
/// both, so it can save where playback is.
/// </summary>
public sealed partial class NowPlaying : INowPlaying
{
    /// <summary>The name of Now Playing's own thread, where commands run and events are raised.</summary>
    public const string ThreadName = "kitara-now-playing";

    /// <summary>How many of the Entries that follow are asked for their album at a time: most albums end within one read.</summary>
    private const int RestOfAlbumChunk = 100;

    private readonly IPlayer _player;
    private readonly ILibrary _library;
    private readonly ILogger<NowPlaying> _logger;
    private readonly BlockingCollection<Action> _queue = [];
    private readonly Thread _thread;
    private NowPlayingSnapshot _current = NowPlayingSnapshot.Empty;

    // Used on Now Playing's thread only.
    private readonly Random _random;
    private readonly ShuffleOrder _shuffle;
    private readonly EntryList _list;
    private readonly NowPlayingSaver _saver;
    private readonly StartUpMode _startUp;
    private readonly DiskQuestions _disks;
    private readonly ITimer _positionSaveTimer;
    private SavedState _saved; // last given to the saver
    private bool _isSavingPosition; // the timer runs
    private PlayingEntry? _playing;
    private PlayerSnapshot _playerState = PlayerSnapshot.Empty;
    private PlayerError? _passedOver;
    private readonly HashSet<EntryId> _broken = []; // those that failed while they played, since one played to its end or the user moved
    private int _followFrom; // the first of the player's opens that is about the playing Entry
    private bool _isResumedPaused; // opened paused at start-up and not played since
    private int _keepPlayed; // 0: all
    private bool _playGoesOn; // stopped by stop after: Play starts the Entry that follows
    private CrossfadeSettings? _crossfade; // null while it is off
    private TimeSpan _readAhead; // how much sooner than usual the next Entry is prepared
    private bool _stopRequested; // since the last open: the player may end the file before it hears of the stop

    /// <param name="random">What random picks come from; used on Now Playing's thread only.</param>
    /// <param name="startUp">What to do with the saved list.</param>
    /// <param name="time">What times the saves of the position.</param>
    /// <param name="equaliser">As for <see cref="SetEqualiser"/>: what resumes has its curve from the first sample.</param>
    /// <param name="patience">How long a command waits to hear of a disk whether a file is there and what its tags say; then it goes on without. Null for as long as it takes.</param>
    public NowPlaying(
        IPlayer player, ILibrary library, ILogger<NowPlaying> logger,
        Random? random = null, StartUpMode startUp = StartUpMode.DoNothing, TimeProvider? time = null,
        EqualiserChoice? equaliser = null, TimeSpan? patience = null)
    {
        _disks = new DiskQuestions(patience ?? Timeout.InfiniteTimeSpan) { Answered = () => TryEnqueue(FillInFields) };
        _equaliser = equaliser;
        _startUp = startUp;
        _positionSaveTimer = (time ?? TimeProvider.System).CreateTimer(_ => TryEnqueue(Save), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _random = random ?? Random.Shared;
        _shuffle = new ShuffleOrder(
            _random,
            // Playback goes on in an order that a failed read made plainer, rather than not at all.
            (entries, fields) => Read(() => FieldsOf(entries, fields), [.. entries.Select(_ => FieldValues.Empty)]),
            () => Read(() => Wait(library.FindTracksKeptInSequenceAsync()), []));
        _list = new EntryList(_shuffle);
        _player = player;
        _library = library;
        _logger = logger;
        _saver = new NowPlayingSaver(library, logger);
        _saved = StateNow(); // empty, as a new Library
        _saver.StartFrom(_saved);
        _player.Changed += OnPlayerChanged;
        _library.Changed += OnLibraryChanged;
        _queue.Add(Restore); // before any command
        _thread = new Thread(Run) { IsBackground = true, Name = ThreadName };
        _thread.Start();
    }

    /// <summary>The <b>Fields</b> read for the playing <b>Entry</b> when it is a <b>Track</b>: its name and, for when it is not open, its length.</summary>
    public static IReadOnlyList<FieldCode> DisplayFields { get; } = [FieldCode.Title, FieldCode.Artist, FieldCode.Album, FieldCode.FileDuration];

    /// <summary>All that is read of an <b>Entry</b> as it starts.</summary>
    private static readonly IReadOnlyList<FieldCode> StartFields = [.. DisplayFields, .. TrackEqualiser.Fields];

    /// <summary>How many <b>Upcoming entries</b> a snapshot holds at most.</summary>
    public const int UpcomingLimit = 100;

    /// <summary>How far an <b>Entry</b> must have played for <see cref="Previous"/> to start it again instead of going back.</summary>
    public static TimeSpan RestartThreshold { get; } = TimeSpan.FromSeconds(20);

    /// <summary>How often the position is saved while an <b>Entry</b> plays or is paused.</summary>
    public static TimeSpan PositionSaveInterval { get; } = TimeSpan.FromSeconds(5);

    /// <summary>How long before the playing <b>Entry</b> ends, or before its crossfade begins, the next one is prepared, so that it is there in time. With a longer buffer that is added.</summary>
    public static TimeSpan JoinLead { get; } = TimeSpan.FromSeconds(3.5);

    /// <summary>The <see cref="RestartThreshold"/> with <see cref="RepeatMode.One"/>.</summary>
    public static TimeSpan RepeatOneRestartThreshold { get; } = TimeSpan.FromSeconds(1);

    /// <summary>For tests: as <see cref="DiskQuestions.Asking"/>.</summary>
    internal Action<string>? AskingDisk { set => _disks.Asking = value; }

    /// <summary>For tests.</summary>
    internal DiskPatience Patience => _disks.Patience;

    public NowPlayingSnapshot Current => Volatile.Read(ref _current);

    public event EventHandler<NowPlayingSnapshot>? Changed;

    public Task PlayNowAsync(IReadOnlyList<TrackId> tracks, int start)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(start, tracks.Count);
        return RunAsync(() => PlayTracks(tracks, start));
    }

    public Task PlayNowAsync(IReadOnlyList<TrackId> tracks)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        return RunAsync(() => PlayFirst(tracks));
    }

    public Task PlayAlbumNowAsync(TrackId track, bool startAtTrack) => RunAsync(() =>
    {
        var album = Wait(_library.FindAlbumTracksAsync(track));
        if (!startAtTrack) PlayFirst(album);
        else if (album.Count == 0) PlayTracks([track], 0);
        else PlayTracks(album, album.ToList().IndexOf(track));
    });

    public Task PlayRandomAsync(IReadOnlyList<TrackId> tracks)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        return RunAsync(() => PlayRandom(tracks));
    }

    public Task PlayShuffledAsync(IReadOnlyList<TrackId> tracks, int? first = null)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        if (first is { } place)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(place, nameof(first));
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(place, tracks.Count, nameof(first));
        }

        return RunAsync(() =>
        {
            var read = Wait(_library.ReadFieldsAsync(tracks, [FieldCode.FilePath, .. _shuffle.FieldsNeeded]));
            Entry? chosen = null;
            var entries = new List<Entry>(tracks.Count);
            var fields = new List<FieldValues>(tracks.Count);
            for (var i = 0; i < tracks.Count; i++)
            {
                if (!read.TryGetValue(tracks[i], out var values)) continue;
                entries.Add(_list.Create(tracks[i], values[FieldCode.FilePath].Text!));
                fields.Add(values);
                if (i == first) chosen = entries[^1];
            }

            PlayShuffled(entries, fields, chosen);
        });
    }

    public Task PlayLibraryShuffledAsync() =>
        RunAsync(() =>
        {
            var library = Wait(_library.ReadAllFieldsAsync([FieldCode.FilePath, .. _shuffle.FieldsNeeded]));
            PlayShuffled(
                [.. library.Select(track => _list.Create(track.Key, track.Value[FieldCode.FilePath].Text!))],
                [.. library.Select(track => track.Value)],
                first: null);
        });

    public Task PlayFileAsync(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return RunAsync(() =>
        {
            var entry = _list.Create(track: null, path, ReadFileFields(path));
            _list.Replace([entry], entry);
            StartFirstPlayable(_list.PlayingAndFollowing);
        });
    }

    public Task QueueNextAsync(IReadOnlyList<TrackId> tracks)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        return RunAsync(() => Add(tracks, _list.QueueNext));
    }

    public Task QueueNextAndPlayAsync(IReadOnlyList<TrackId> tracks)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        return RunAsync(() => Add(tracks, entries =>
        {
            _list.QueueFirst(entries);
            Skip(() => _list.StartingAt(entries[0]));
        }));
    }

    public Task QueueLastAsync(IReadOnlyList<TrackId> tracks)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        return RunAsync(() => Add(tracks, _list.QueueLast));
    }

    public Task QueueAlbumNextAsync(TrackId track) => RunAsync(() =>
    {
        var album = Wait(_library.FindAlbumTracksAsync(track));
        Add(album, entries => _list.QueueAlbumNext(entries, _list.Queued.Count == 0 && !_list.IsShuffled ? RestOfPlayingAlbum() : 0));
    });

    public void PlayEntry(EntryId entry) => LeavePlaying(() =>
    {
        if (_list.Entries.FirstOrDefault(other => other.Id == entry) is { } chosen) Skip(() => _list.Choosing(chosen), isChosen: true);
    });

    public void FollowCursor(TrackId? track) => TryPost(() =>
    {
        _list.Select(track is { } selected ? CreateEntries([selected])[0] : null);
        Publish();
    });

    public void SetKeepPlayed(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        TryPost(() =>
        {
            _keepPlayed = count;
            KeepPlayed();
            if (!ReferenceEquals(_list.Entries, _current.Entries)) Publish();
        });
    }

    public void Next()
    {
        var asked = Current.Playing;
        LeavePlaying(() =>
        {
            if (!HasEndedAtJoin(asked)) Skip(() => _list.AfterNext); // else that was the skip
        });
    }

    public void Previous() => LeavePlaying(() =>
    {
        if (IsPastRestartThreshold) Skip(() => _list.PlayingAndFollowing, goesBack: entry => entry.Id == _list.Playing?.Id);
        else Skip(() => _list.Earlier, goesBack: _ => true);
    });

    public void NextAlbum()
    {
        var asked = Current.Playing;
        LeavePlaying(() =>
        {
            if (!HasEndedAtJoin(asked) || !IsOnAnotherAlbumThan(asked!.Entry)) Skip(() => StartingAt(_list.FindNextAlbum(AlbumsOf))); // else that was the step
        });
    }

    public void PreviousAlbum() => LeavePlaying(() =>
    {
        if (_list.Repeat == RepeatMode.One) return;
        var target = _list.FindPreviousAlbum(AlbumsOf);
        Skip(() => StartingAt(target), goesBack: entry => entry.Id == target?.Id || _list.IsUpToPlaying(entry));
    });

    public void SetRepeat(RepeatMode mode) => TryPost(() =>
    {
        if (_list.Repeat == mode) return;
        _list.Repeat = mode;
        Publish();
    });

    public void SetShuffle(bool on) => TryPost(() =>
    {
        if (_list.IsShuffled == on) return;
        _list.SetShuffled(on);
        Publish();
    });

    public void SetShuffleSettings(ShuffleSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        TryPost(() =>
        {
            if (_shuffle.Settings == settings) return;
            _list.SetShuffleSettings(settings);
            Publish();
        });
    }

    public void Play() => TryPost(DoPlay);

    public void Pause() => TryPost(_player.Pause);

    public void TogglePlayPause() => TryPost(() =>
    {
        if (IsStopped || _isResumedPaused) DoPlay();
        else _player.TogglePlayPause();
    });

    public void Stop() => LeavePlaying(() =>
    {
        _stopRequested = true;
        _player.Stop();
        SetStopAfterNow(null);
    });

    public void ToggleStopAfterCurrent() => TryPost(() =>
        SetStopAfterNow(_list.StopAfter is null ? EntriesToPlay().FirstOrDefault()?.Id : null));

    public void SetStopAfter(EntryId? entry) => TryPost(() => SetStopAfterNow(entry));

    public void Seek(TimeSpan position)
    {
        var asked = Current.Playing;
        TryPost(() =>
        {
            // The place is in what the caller saw play, not in what has followed that by itself since.
            if (!HasEndedAtJoin(asked)) _player.Seek(position);
        });
    }

    public void SetVolume(double gain) => _player.SetVolume(gain);

    public void SetSmoothFades(bool on) => _player.SetSmoothFades(on);

    public void SetOutputDevice(AudioDevice? device, bool isExclusive = false, FixedRate? fixedRate = null) => _player.SetOutputDevice(device, isExclusive, fixedRate);

    public void SetBufferLength(TimeSpan length)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(length, BufferLengths.Normal);
        _player.SetBufferLength(length); // first: the next Entry is then prepared with that
        TryPost(() => _readAhead = length > BufferLengths.Normal ? length : TimeSpan.Zero);
    }

    public void SetCrossfade(CrossfadeSettings? settings)
    {
        if (settings is not null)
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(settings.Period, TimeSpan.Zero);
            ArgumentOutOfRangeException.ThrowIfLessThan(settings.FadeIn, TimeSpan.Zero);
        }

        TryPost(() =>
        {
            _crossfade = settings;
            _mayOverlap = null;
        });
    }

    public void Dispose()
    {
        if (_queue.IsAddingCompleted) return;
        _player.Changed -= OnPlayerChanged;
        _library.Changed -= OnLibraryChanged;
        _positionSaveTimer.Dispose();
        _disks.BeginToClose();
        _player.BeginToClose();
        _queue.CompleteAdding();
        if (Thread.CurrentThread != _thread) _thread.Join();
    }

    // ------------------------------------------------------------------ Now Playing's thread

    /// <summary>What was asked before Dispose still runs, for what is saved.</summary>
    private bool IsClosing => _queue.IsAddingCompleted;

    private bool IsPlaying => !_stopRequested && _playerState.State == PlayerState.Playing;

    private bool IsPastRestartThreshold =>
        IsPlaying && _playerState.Position > (_list.Repeat == RepeatMode.One ? RepeatOneRestartThreshold : RestartThreshold);

    private bool IsStopped => _stopRequested || _playerState.State is PlayerState.Stopped or PlayerState.NoFile;

    private void Run()
    {
        foreach (var action in _queue.GetConsumingEnumerable())
        {
            Try(action);
            if (!IsClosing) PrepareNext(); // else nothing is to follow any more
        }

        // Disposed: what was asked before has run.
        Try(DiscardNext);
        Try(Save);
        Try(_saver.WaitUntilSaved);
    }

    /// <summary>Runs one step. What it throws is logged and holds up nothing that comes after it.</summary>
    private void Try(Action step)
    {
        try
        {
            step();
        }
        catch (Exception ex)
        {
            LogCommandFailed(_logger, ex);
        }
    }

    /// <summary>Brings back the list saved in the Library, or deletes it, as the start-up mode says.</summary>
    private void Restore()
    {
        if (_startUp == StartUpMode.ClearList)
        {
            _saver.StartFrom(null);
            Save();
            return;
        }

        var saved = Wait(_library.ReadNowPlayingAsync());
        if (saved.Entries.Count == 0) return;
        Entry[] entries = [.. saved.Entries.Select(entry => _list.Create(entry.Track, entry.Path))];
        Entry[] queued = [.. saved.Queued.Where(place => place >= 0 && place < entries.Length).Select(place => entries[place])];
        Entry[] skipped = [.. saved.Skipped.Where(place => place >= 0 && place < entries.Length).Select(place => entries[place])];
        _list.Restore(entries, saved.Playback.PlayingIndex, saved.Playback.PlayingPath, queued, saved.Playback.QueuedSinceStart, skipped);
        _saved = StateNow() with { Playback = saved.Playback };
        _saver.StartFrom(_saved);
        if (_list.Playing is { } entry)
        {
            _playGoesOn = saved.Playback.PlayGoesOn;
            _playing = new PlayingEntry(entry, FieldsOf(entry));
            _playerState = _playerState with { State = PlayerState.Stopped, Path = entry.Path, Duration = _playing.Fields[FieldCode.FileDuration].Time ?? TimeSpan.Zero };
            if (_startUp is StartUpMode.ResumePosition or StartUpMode.ResumePlayback && saved.Playback.Position > TimeSpan.Zero)
            {
                OpenPaused(entry, saved.Playback.Position);
            }
        }

        Publish();
        // Without an output it waits for the user, who by the time there is one may not want it to play.
        if (_isResumedPaused && _playerState.OutputLoss is null && _startUp == StartUpMode.ResumePlayback && saved.Playback.State == SavedPlaybackState.Playing) _player.Play();
    }

    /// <summary>
    /// Opens the playing <paramref name="entry"/> paused at <paramref name="position"/>, also when there is no output for it: Play then
    /// looks for one again. When the file cannot open or wait there, it stays stopped at its start, with no error: Play tries it again.
    /// </summary>
    private void OpenPaused(Entry entry, TimeSpan position)
    {
        if (new FileCheck(_disks).FindError(entry.Path) is not null) return;
        _playingEqualiser = EqualiserWith(_playing!.Fields);
        var opened = Wait(_player.OpenPausedAsync(entry.Path, position, _playingEqualiser));
        if (opened.State != PlayerState.Paused)
        {
            _followFrom = opened.OpenId + 1; // what the player raises about it is of no interest
            return;
        }

        _followFrom = opened.OpenId;
        _playerState = opened;
        _isResumedPaused = true;
    }

    private void PlayFirst(IReadOnlyList<TrackId> tracks)
    {
        Entry[] entries = [.. CreateEntries(tracks).OfType<Entry>()];
        if (entries.Length > 0) ReplaceAndStart(entries, entries[0]);
    }

    private void PlayTracks(IReadOnlyList<TrackId> tracks, int start)
    {
        var entries = CreateEntries(tracks);
        if (entries[start] is not { } first) return;
        ReplaceAndStart([.. entries.OfType<Entry>()], first);
    }

    /// <summary>Replaces the list with <paramref name="entries"/> and starts <paramref name="first"/>, one of them.</summary>
    private void ReplaceAndStart(Entry[] entries, Entry first)
    {
        _list.Replace(entries, first);
        StartFirstPlayable(_list.PlayingAndFollowing);
    }

    /// <summary>
    /// Gives new Entries for <paramref name="tracks"/> to <paramref name="add"/>, which puts them in the
    /// list, and raises the change.
    /// </summary>
    private void Add(IReadOnlyList<TrackId> tracks, Action<IReadOnlyList<Entry>> add)
    {
        Entry[] entries = [.. CreateEntries(tracks).OfType<Entry>()];
        if (entries.Length == 0) return;
        add(entries);
        Publish();
    }

    /// <summary>How many Entries directly after the playing one are on its album; asked while nothing is queued.</summary>
    private int RestOfPlayingAlbum()
    {
        if (_list.Playing is not { } playing || AlbumsOf([playing])[0] is not { } album) return 0;
        var count = 0;
        foreach (var chunk in _list.Upcoming.Chunk(RestOfAlbumChunk))
        {
            var same = AlbumsOf(chunk).TakeWhile(other => other == album).Count();
            count += same;
            if (same < chunk.Length) break;
        }

        return count;
    }

    private void PlayRandom(IReadOnlyList<TrackId> tracks)
    {
        Entry[] entries = [.. CreateEntries(tracks).OfType<Entry>()];
        if (entries.Length == 0) return;
        var playingTrack = _list.Playing?.Track;
        if (_list.IsShuffled)
        {
            var playing = playingTrack is null ? null : Array.Find(entries, entry => entry.Track == playingTrack);
            _list.Replace(entries, _shuffle.Arrange(entries, first: null, last: playing)[0]);
            StartFirstPlayable(_list.PlayingAndFollowing);
            return;
        }

        var picks = entries.ToArray();
        _random.Shuffle(picks);
        if (playingTrack is not null && picks[0].Track == playingTrack) (picks[0], picks[^1]) = (picks[^1], picks[0]);
        _list.Replace(entries, picks[0]);
        StartFirstPlayable(picks);
    }

    /// <param name="fields">The <see cref="ShuffleOrder.FieldsNeeded"/> of each of the entries, read with their paths: a big list starts sooner than with two reads.</param>
    private void PlayShuffled(IReadOnlyList<Entry> entries, IReadOnlyList<FieldValues> fields, Entry? first)
    {
        var shuffled = _shuffle.Arrange(entries, first, fields: fields);
        if (shuffled.Length == 0) return;
        _list.Replace(shuffled, shuffled[0]);
        StartFirstPlayable(_list.PlayingAndFollowing);
    }

    /// <summary>A new Entry for each of the <b>Tracks</b>; null for one the Library no longer has.</summary>
    private Entry?[] CreateEntries(IReadOnlyList<TrackId> tracks)
    {
        var paths = Wait(_library.FindPathsAsync(tracks));
        return [.. tracks.Select(track => paths.TryGetValue(track, out var path) ? _list.Create(track, path) : null)];
    }

    private IEnumerable<Entry> StartingAt(Entry? entry) => entry is null ? [] : _list.StartingAt(entry);

    /// <summary>Moves to the first of the <paramref name="candidates"/> that can play because the user asks for it.</summary>
    /// <param name="goesBack">Which of them, as for <see cref="EntryList.MoveTo"/>; null for none.</param>
    /// <param name="isChosen">As for <see cref="EntryList.MoveTo"/>.</param>
    private void Skip(Func<IEnumerable<Entry>> candidates, Func<Entry, bool>? goesBack = null, bool isChosen = false)
    {
        _broken.Clear();
        SetStopAfterNow(null);
        StartFirstPlayable(candidates(), goesBack: goesBack, isChosen: isChosen);
    }

    private void SetStopAfterNow(EntryId? entry)
    {
        var before = _list.StopAfter;
        _list.SetStopAfter(entry);
        if (_list.StopAfter?.Id != before?.Id) Publish();
    }

    private void DoPlay()
    {
        if (!IsStopped)
        {
            _isResumedPaused = false; // from here on what happens to it leads to the next, as for any other
            _player.Play();
            return;
        }

        _broken.Clear(); // what failed may be there again
        // The playing one from its start uses up nothing that is queued. When playback goes on, it can also be the first of a new random order.
        StartFirstPlayable(EntriesToPlay(), goesBack: GoesOnWithPlay ? null : entry => entry.Id == _list.Playing?.Id);
    }

    /// <summary>What Play tries while stopped: the playing Entry from its start (or the first to play), or after a stop that was asked for at its end, what follows it (if anything).</summary>
    private IEnumerable<Entry> EntriesToPlay() =>
        GoesOnWithPlay ? _list.Following : _list.PlayingAndFollowing;

    private bool GoesOnWithPlay => _playGoesOn && _list.Following.Any();

    /// <summary>
    /// Starts the first of <paramref name="candidates"/> that can play and makes it the playing
    /// <b>Entry</b>; does nothing without any. Entries whose file is missing, <b>Not accessible</b> or
    /// fails to open are passed over. When none can play, playback stops and the playing Entry stays.
    /// A failed output stops at the Entry it failed with: the others would fail too.
    /// </summary>
    /// <param name="passedOver">Why the playing Entry stopped playing, when that is what starts another.</param>
    /// <param name="goesBack">As for <see cref="Skip"/>.</param>
    /// <param name="isChosen">As for <see cref="EntryList.MoveTo"/>.</param>
    private void StartFirstPlayable(IEnumerable<Entry> candidates, PlayerError? passedOver = null, Func<Entry, bool>? goesBack = null, bool isChosen = false)
    {
        var files = new FileCheck(_disks);
        PlayerError? playingFailed = null;
        var passed = 0;
        foreach (var entry in candidates)
        {
            var error = files.FindError(entry.Path);
            if (error is null && IsClosing && _disks.OwesAnswer(entry.Path))
            {
                // It would not be heard before the end, so the player isn't asked: many such starts would hold up the closing, most of all on a busy computer.
                LeaveFileOfPlayer();
                _playerState = _playerState with { State = PlayerState.Playing, Path = entry.Path, Duration = TimeSpan.Zero, Position = TimeSpan.Zero, LastError = null, HasEnded = false };
                FollowStarted(entry, FieldValues.Empty, passed, passedOver, goesBack?.Invoke(entry) ?? false, isChosen);
                return;
            }

            if (error is null)
            {
                var fields = FieldsOf(entry);
                _next = null; // the player discards it
                var equaliser = EqualiserWith(fields);
                var opened = Wait(_player.OpenAsync(entry.Path, OverlapOfSkip(entry), equaliser));
                _followFrom = opened.OpenId;
                error = opened.LastError;
                if (error is null || error.IsOfOutput)
                {
                    _playerState = opened;
                    _playingEqualiser = equaliser;
                    FollowStarted(entry, fields, passed, passedOver, goesBack?.Invoke(entry) ?? false, isChosen);
                    return;
                }
            }

            passed++;
            passedOver = error;
            if (entry.Id == _list.Playing?.Id) playingFailed = error;
        }

        if (passedOver is null) return; // no candidates
        if (passed > 0) LogPassedOver(_logger, passed, passedOver.Path, passedOver.Message);
        var stillGoesOn = _playGoesOn && _playing?.Entry.Id == _list.Playing?.Id; // what follows a stop at an Entry's end did not start
        StopAtPlaying(playingFailed, passedOver);
        TakeStopAfter();
        _playGoesOn |= stillGoesOn;
        Publish();
    }

    /// <summary>Makes <paramref name="entry"/>, which the player has started, the playing one.</summary>
    /// <param name="passed">How many Entries were passed over on the way to it.</param>
    /// <param name="passedOver">As for <see cref="StartFirstPlayable"/>, or why the last of those cannot play.</param>
    private void FollowStarted(Entry entry, FieldValues fields, int passed, PlayerError? passedOver, bool goesBack = false, bool isChosen = false)
    {
        if (passed > 0) LogPassedOver(_logger, passed, passedOver!.Path, passedOver.Message);
        _list.MoveTo(entry, goesBack, isChosen);
        KeepPlayed();
        _playing = new PlayingEntry(entry, fields);
        _passedOver = passedOver;
        _stopRequested = _isResumedPaused = false;
        _playGoesOn = false;
        _cannotFollow.Clear();
        _mayOverlap = null; // the same two can follow each other again
        Publish();
    }

    /// <summary>What the player has, and may have next, is not about the playing Entry any more.</summary>
    private void LeaveFileOfPlayer()
    {
        _next = null; // the player discards it
        _followFrom = Math.Max(_followFrom, _player.Current.OpenId) + 1; // what it still raises is about files that are over, also when the last one was opened again for another output
    }

    private void KeepPlayed()
    {
        // With Repeat All they play again: without them, each round would be shorter than the last.
        if (_keepPlayed > 0 && _list.Repeat != RepeatMode.All) _list.KeepPlayed(_keepPlayed);
    }

    /// <summary>Stops at the list's playing Entry, which can play again unless it failed: after a pass that found nothing to play, or when that Entry is another now.</summary>
    private void StopAtPlaying(PlayerError? playingFailed = null, PlayerError? passedOver = null)
    {
        _list.LetGoOfRemoved();
        _player.Stop();
        LeaveFileOfPlayer();
        var isSame = _playing?.Entry.Id == _list.Playing?.Id;
        if (!isSame) _playing = _list.Playing is { } playing ? new PlayingEntry(playing, FieldsOf(playing)) : null;
        _playerState = new PlayerSnapshot(
            _playing is null ? PlayerState.NoFile : PlayerState.Stopped,
            _playing?.Entry.Path,
            isSame ? _playerState.Duration : TimeSpan.Zero,
            TimeSpan.Zero,
            playingFailed ?? (isSame ? _playerState.LastError : null)) { OutputChoice = _playerState.OutputChoice };
        _passedOver = passedOver;
    }

    /// <summary>Playback stopped by itself: clears stop after, and has Play go on past where it stopped.</summary>
    private void TakeStopAfter()
    {
        _playGoesOn = _list.StopAfter is not null;
        _list.SetStopAfter(null);
    }

    /// <summary>What <paramref name="entry"/> is shown and heard with; empty when that cannot be read, which keeps no Entry from playing.</summary>
    private FieldValues FieldsOf(Entry entry) => ReadFieldsOf(entry) ?? FieldValues.Empty;

    /// <summary>As <see cref="FieldsOf(Entry)"/>, but null when they cannot be read.</summary>
    private FieldValues? ReadFieldsOf(Entry entry) => Read<FieldValues?>(
        () => entry.Track is { } track && Wait(_library.ReadFieldsAsync([track], StartFields)).TryGetValue(track, out var found) ? found : FileFieldsOf(entry),
        null);

    /// <summary>What <paramref name="read"/> gives, or <paramref name="otherwise"/> when it throws, which is logged.</summary>
    private T Read<T>(Func<T> read, T otherwise)
    {
        var result = otherwise;
        Try(() => result = read());
        return result;
    }

    /// <summary>The Fields from the file's tags, for one that the Library does not know: a file outside it, or a Track that left it.</summary>
    private FieldValues FileFieldsOf(Entry entry) => entry.FileFields ?? ReadFileFields(entry.Path) ?? FieldValues.Empty;

    /// <summary>Null when the disk doesn't give them in time.</summary>
    private FieldValues? ReadFileFields(string path) => _disks.Ask(path, $"tags of {path}", () => Wait(_library.ReadFileFieldsAsync(path)), unknown: null);

    /// <summary>A disk has answered late: if that kept the Fields of the playing Entry from being read, it gets them now.</summary>
    private void FillInFields()
    {
        if (_playing is not { Fields.Count: 0 } playing || ReadFieldsOf(playing.Entry) is not { Count: > 0 } fields) return;
        _playing = playing with { Fields = fields };
        if (_playingEqualiser?.Follow(fields) == true) _player.UpdateEqualiser();
        Publish();
    }

    /// <summary>The <paramref name="fields"/> of each of <paramref name="entries"/>, in order, read from the Library in one go (more for a file that it does not know).</summary>
    private FieldValues[] FieldsOf(IReadOnlyList<Entry> entries, IReadOnlyList<FieldCode> fields)
    {
        var read = Wait(_library.ReadFieldsAsync([.. entries.Select(entry => entry.Track).OfType<TrackId>().Distinct()], fields));
        return [.. entries.Select(entry => entry.Track is { } track && read.TryGetValue(track, out var found) ? found : FileFieldsOf(entry))];
    }

    /// <summary>The album of each of <paramref name="entries"/>, in order; null for one without.</summary>
    private Album?[] AlbumsOf(IReadOnlyList<Entry> entries) => [.. FieldsOf(entries, Album.Fields).Select(Album.Of)];

    private bool IsOnAnotherAlbumThan(Entry entry) =>
        _list.Playing is { } playing && AlbumsOf([entry, playing]) is [var before, { } now] && now != before;

    private void FollowPlayer(PlayerSnapshot snapshot)
    {
        // What the player raised before the last open came back is about another Entry, or already published.
        var isOver = _playing is null || snapshot.OpenId < _followFrom || ReferenceEquals(snapshot, _playerState);
        if (snapshot.OutputChoice > _playerState.OutputChoice && (isOver || snapshot == _playerState with { OutputChoice = snapshot.OutputChoice }))
        {
            _playerState = _playerState with { OutputChoice = snapshot.OutputChoice }; // nothing else is new: an end or a failure has been dealt with
            Publish();
            return;
        }

        if (isOver) return;
        if (snapshot.JoinCount > _playerState.JoinCount && _next is { } next)
        {
            FollowJoin(next, snapshot);
            return;
        }

        if (_playerState.State == PlayerState.Paused && snapshot.State == PlayerState.Playing) _cannotFollow.Clear(); // a pause can be long
        _playerState = snapshot;
        if (!snapshot.IsPlayingOrPaused) _next = null; // the player has discarded it
        if (snapshot.State == PlayerState.Playing) _isResumedPaused = false;
        // A file that fails before the user played it does not start another.
        if (_stopRequested && !snapshot.IsPlayingOrPaused && IsPlayingRemoved)
        {
            StopAtPlaying();
            Publish();
        }
        else if (_stopRequested || _isResumedPaused) Publish();
        else if (snapshot.HasEnded) GoOn(GoOnAfterEnd);
        else if (snapshot.LastError is { IsOfOutput: false } error) GoOn(() => GoOnAfterBreak(_playing!.Entry, error));
        else Publish();
    }

    /// <summary>Has <paramref name="start"/> start what follows. If it throws before anything plays, playback has stopped, and says so.</summary>
    private void GoOn(Action start)
    {
        Try(start);
        if (!IsStopped || !_current.IsPlayingOrPaused) return;
        StopAtPlaying();
        Publish();
    }

    private void GoOnAfterEnd()
    {
        _broken.Clear();
        if (_list.AfterPlaying is not null)
        {
            StartFirstPlayable(_list.AfterEnd);
            return;
        }

        TakeStopAfter();
        _player.Stop(); // it has, but doesn't know that nothing follows
        if (IsPlayingRemoved) StopAtPlaying();
        Publish();
    }

    /// <summary>Goes on after <paramref name="broken"/> failed while it played. An Entry that did so is not tried again on the way, or repeating a list of such files would never stop.</summary>
    private void GoOnAfterBreak(Entry broken, PlayerError error)
    {
        _broken.Add(broken.Id);
        StartFirstPlayable(_list.AfterEnd.Where(entry => !_broken.Contains(entry.Id)), error);
    }

    /// <summary>The player's; until it knows that, as when a disk holds the file up, what the Library says.</summary>
    private TimeSpan LengthToShow =>
        _playerState.Duration == TimeSpan.Zero && _playerState.IsPlayingOrPaused ? _playing?.Fields[FieldCode.FileDuration].Time ?? TimeSpan.Zero : _playerState.Duration;

    private void Publish()
    {
        var snapshot = new NowPlayingSnapshot(
            _list.Entries, _playing, _list.AfterPlaying, _playerState.State, LengthToShow, _playerState.Position, _playerState.LastError)
        {
            Queued = _list.Queued,
            Skipped = _list.Skipped,
            Upcoming = UpcomingNow(),
            PassedOver = _passedOver,
            MissingDevice = _playerState.MissingDevice,
            SharedFallback = _playerState.SharedFallback,
            OutputLoss = _playerState.OutputLoss,
            OutputChoice = _playerState.OutputChoice,
            Repeat = _list.Repeat,
            IsShuffled = _list.IsShuffled,
            StopAfter = _list.StopAfter?.Id,
            LastChange = _list.LastChange,
            Equaliser = _playingEqualiser,
        };
        TimePositionSaves();
        Volatile.Write(ref _current, snapshot);
        Changed?.Invoke(this, snapshot);
        if (!IsClosing && !StateNow().IsSameButPosition(_saved)) Save(); // else once, at the end
    }

    /// <summary>The first <b>Upcoming entries</b>: the same object as in the last snapshot while they are the same.</summary>
    private IReadOnlyList<Entry> UpcomingNow()
    {
        Entry[] upcoming = [.. _list.Upcoming.Take(UpcomingLimit)];
        return upcoming.SequenceEqual(_current.Upcoming, ReferenceEqualityComparer.Instance) ? _current.Upcoming : upcoming;
    }

    /// <summary>Runs the timer of the position saves while there is a position that can change.</summary>
    private void TimePositionSaves()
    {
        if (_playerState.IsPlayingOrPaused == _isSavingPosition) return;
        _isSavingPosition = !_isSavingPosition;
        var interval = _isSavingPosition ? PositionSaveInterval : Timeout.InfiniteTimeSpan;
        _positionSaveTimer.Change(interval, interval);
    }

    /// <summary>Has the list and where playback is saved; the Library writes them on its own thread.</summary>
    private void Save()
    {
        _saved = StateNow();
        _saver.Save(_saved);
    }

    private SavedState StateNow()
    {
        var (state, position) = _playerState.State switch
        {
            PlayerState.Playing when !_stopRequested => (SavedPlaybackState.Playing, _playerState.Position),
            PlayerState.Paused when !_stopRequested => (SavedPlaybackState.Paused, _playerState.Position),
            _ => (SavedPlaybackState.Stopped, TimeSpan.Zero),
        };
        return new SavedState(
            _list.Entries, _list.Queued, _list.Skipped,
            new SavedPlayback(_list.PlayingIndex, _list.Playing?.Path, position, state) { QueuedSinceStart = _list.QueuedSinceStart, PlayGoesOn = _playGoesOn });
    }

    /// <summary>Waits for the Library or the player: this thread takes one command at a time, so nothing overtakes it.</summary>
    private static T Wait<T>(Task<T> task) => task.GetAwaiter().GetResult();

    // ------------------------------------------------------------------ any thread

    // Raised on Playback's thread.
    private void OnPlayerChanged(object? sender, PlayerSnapshot snapshot) => TryEnqueue(() => FollowPlayer(snapshot));

    // Raised on the Library's thread.
    private void OnLibraryChanged(object? sender, LibraryChange change)
    {
        if (Interlocked.Exchange(ref _isLibraryChangeWaiting, 1) == 0) TryEnqueue(FollowLibrary);
    }

    /// <summary>Queues <paramref name="command"/>; the task completes once it has run (or failed, which is logged), or at once after Dispose.</summary>
    private Task RunAsync(Action command)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!TryPost(() =>
            {
                try { command(); }
                finally { done.SetResult(); }
            }))
            done.SetResult();
        return done.Task;
    }

    /// <summary>
    /// Queues a command. What it says is about the Entry that plays when it runs, so none starts by itself
    /// meanwhile. That includes its reads of the Library: with those first, the next Entry could start before a change asked
    /// for in time was made. A big list then leaves a short gap when the playing Entry ends during that very command.
    /// </summary>
    private bool TryPost(Action command) => TryEnqueue(() =>
    {
        Try(HoldNext); // the command runs whatever that does
        command();
    });

    /// <summary>As <see cref="TryPost"/>, for a command after which the playing Entry is over: nothing follows that by itself any more, however long the command has to wait for its turn.</summary>
    private void LeavePlaying(Action command)
    {
        _player.DiscardNext();
        TryPost(() =>
        {
            DiscardNext();
            command();
        });
    }

    private bool TryEnqueue(Action action)
    {
        try
        {
            _queue.Add(action);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false; // disposed
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Count} entries cannot play and were passed over; the last was {Path} ({Detail})")]
    private static partial void LogPassedOver(ILogger logger, int count, string path, string detail);

    [LoggerMessage(Level = LogLevel.Error, Message = "A Now Playing command failed unexpectedly")]
    private static partial void LogCommandFailed(ILogger logger, Exception exception);
}
