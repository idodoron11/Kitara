using System.Collections.Concurrent;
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

    /// <summary>How many Entries at a time are asked for their album: most albums end within one read.</summary>
    private const int AlbumReadChunk = 100;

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
    private readonly ITimer _positionSaveTimer;
    private IReadOnlyList<Entry>? _savedEntries; // the list, Queued entries, Skip list and playing Entry last given to the saver
    private IReadOnlyList<Entry>? _savedQueued;
    private IReadOnlySet<EntryId>? _savedSkipped;
    private Entry? _savedPlaying;
    private SavedPlaybackState _savedState;
    private bool _isSavingPosition; // the timer runs
    private PlayingEntry? _playing;
    private PlayerSnapshot _playerState = PlayerSnapshot.Empty;
    private PlayerError? _passedOver;
    private readonly HashSet<EntryId> _broken = []; // those that failed while they played, since one played to its end or the user moved
    private int _followFrom; // the first of the player's opens that is about the playing Entry
    private bool _isResumedPaused; // opened paused at start-up and not played since
    private int _keepPlayed; // 0: all
    private bool _playGoesOn; // stopped by stop after: Play starts the Entry that follows
    private bool _stopRequested; // since the last open: the player may end the file before it hears of the stop

    /// <param name="random">What random picks come from; used on Now Playing's thread only.</param>
    /// <param name="startUp">What to do with the saved list.</param>
    /// <param name="time">What times the saves of the position.</param>
    public NowPlaying(
        IPlayer player, ILibrary library, ILogger<NowPlaying> logger,
        Random? random = null, StartUpMode startUp = StartUpMode.DoNothing, TimeProvider? time = null)
    {
        _startUp = startUp;
        _positionSaveTimer = (time ?? TimeProvider.System).CreateTimer(_ => TryPost(Save), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _random = random ?? Random.Shared;
        _shuffle = new ShuffleOrder(_random, FieldsOf, () => Wait(library.FindTracksKeptInSequenceAsync()));
        _list = new EntryList(_shuffle);
        _player = player;
        _library = library;
        _logger = logger;
        _saver = new NowPlayingSaver(library, logger);
        _saver.StartFrom(_list.Entries, _list.Queued, _list.Skipped, SavedPlayback.None); // what a new Library holds
        (_savedEntries, _savedQueued, _savedSkipped) = (_list.Entries, _list.Queued, _list.Skipped);
        _player.Changed += OnPlayerChanged;
        _queue.Add(Restore); // before any command
        _thread = new Thread(Run) { IsBackground = true, Name = ThreadName };
        _thread.Start();
    }

    /// <summary>The <b>Fields</b> read for the playing <b>Entry</b> when it is a <b>Track</b>: its name and, for when it is not open, its length.</summary>
    public static IReadOnlyList<FieldCode> DisplayFields { get; } = [FieldCode.Title, FieldCode.Artist, FieldCode.Album, FieldCode.FileDuration];

    /// <summary>How many <b>Upcoming entries</b> a snapshot holds at most.</summary>
    public const int UpcomingLimit = 100;

    /// <summary>How far an <b>Entry</b> must have played for <see cref="Previous"/> to start it again instead of going back.</summary>
    public static TimeSpan RestartThreshold { get; } = TimeSpan.FromSeconds(20);

    /// <summary>How often the position is saved while an <b>Entry</b> plays or is paused.</summary>
    public static TimeSpan PositionSaveInterval { get; } = TimeSpan.FromSeconds(5);

    /// <summary>The <see cref="RestartThreshold"/> with <see cref="RepeatMode.One"/>.</summary>
    public static TimeSpan RepeatOneRestartThreshold { get; } = TimeSpan.FromSeconds(1);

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
            var entry = _list.Create(track: null, path, Wait(_library.ReadFileFieldsAsync(path)));
            _list.Replace([entry], entry);
            StartFirstPlayable(_list.PlayingAndFollowing);
        });
    }

    public Task<IReadOnlyList<TrackId>> QueueNextAsync(IReadOnlyList<TrackId> tracks, DuplicateTracks duplicates = DuplicateTracks.Add)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        return RunAsync(() => Add(tracks, duplicates, _list.QueueNext), whenFailed: []);
    }

    public Task<IReadOnlyList<TrackId>> QueueNextAndPlayAsync(IReadOnlyList<TrackId> tracks, DuplicateTracks duplicates = DuplicateTracks.Add)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        return RunAsync(() => Add(tracks, duplicates, entries =>
        {
            _list.QueueFirst(entries);
            Skip(() => _list.StartingAt(entries[0]));
        }), whenFailed: []);
    }

    public Task<IReadOnlyList<TrackId>> QueueLastAsync(IReadOnlyList<TrackId> tracks, DuplicateTracks duplicates = DuplicateTracks.Add)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        return RunAsync(() => Add(tracks, duplicates, _list.QueueLast), whenFailed: []);
    }

    public Task<IReadOnlyList<TrackId>> QueueAlbumNextAsync(TrackId track, DuplicateTracks duplicates = DuplicateTracks.Add) => RunAsync(() =>
    {
        var album = Wait(_library.FindAlbumTracksAsync(track));
        return Add(album, duplicates, entries => _list.QueueAlbumNext(entries, _list.Queued.Count == 0 && !_list.IsShuffled ? RestOfPlayingAlbum() : 0));
    }, whenFailed: []);

    public void PlayEntry(EntryId entry) => TryPost(() =>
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

    public void Next() => TryPost(() => Skip(() => _list.AfterNext));

    public void Previous() => TryPost(() =>
    {
        if (IsPastRestartThreshold) Skip(() => _list.PlayingAndFollowing, goesBack: entry => entry.Id == _list.Playing?.Id);
        else Skip(() => _list.Earlier, goesBack: _ => true);
    });

    public void NextAlbum() => TryPost(() => Skip(() => StartingAt(_list.FindNextAlbum(AlbumsOf))));

    public void PreviousAlbum() => TryPost(() =>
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
        if (IsStopped) DoPlay();
        else _player.TogglePlayPause();
    });

    public void Stop() => TryPost(() =>
    {
        _stopRequested = true;
        _player.Stop();
        SetStopAfterNow(null);
    });

    public void ToggleStopAfterCurrent() => TryPost(() =>
        SetStopAfterNow(_list.StopAfter is null ? EntriesToPlay().FirstOrDefault()?.Id : null));

    public void SetStopAfter(EntryId? entry) => TryPost(() => SetStopAfterNow(entry));

    public void Seek(TimeSpan position) => TryPost(() => _player.Seek(position));

    public void Dispose()
    {
        if (_queue.IsAddingCompleted) return;
        _player.Changed -= OnPlayerChanged;
        _positionSaveTimer.Dispose();
        _queue.CompleteAdding();
        if (Thread.CurrentThread != _thread) _thread.Join();
    }

    // ------------------------------------------------------------------ Now Playing's thread

    private bool IsPlaying => !_stopRequested && _playerState.State == PlayerState.Playing;

    private bool IsPastRestartThreshold =>
        IsPlaying && _playerState.Position > (_list.Repeat == RepeatMode.One ? RepeatOneRestartThreshold : RestartThreshold);

    private bool IsStopped => _stopRequested || _playerState.State is PlayerState.Stopped or PlayerState.NoFile;

    private void Run()
    {
        foreach (var action in _queue.GetConsumingEnumerable())
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                LogCommandFailed(_logger, ex);
            }
        }

        // Disposed: what was asked before has run.
        Save();
        _saver.WaitUntilSaved();
    }

    /// <summary>Brings back the list saved in the Library, or deletes it, as the start-up mode says.</summary>
    private void Restore()
    {
        if (_startUp == StartUpMode.ClearList)
        {
            _saver.StartFrom(entries: null, queued: [], _list.Skipped, SavedPlayback.None);
            Save();
            return;
        }

        var saved = Wait(_library.ReadNowPlayingAsync());
        if (saved.Entries.Count == 0) return;
        Entry[] entries = [.. saved.Entries.Select(entry => _list.Create(entry.Track, entry.Path))];
        Entry[] queued = [.. saved.Queued.Where(place => place >= 0 && place < entries.Length).Select(place => entries[place])];
        Entry[] skipped = [.. saved.Skipped.Where(place => place >= 0 && place < entries.Length).Select(place => entries[place])];
        _list.Restore(entries, saved.Playback.PlayingIndex, saved.Playback.PlayingPath, queued, saved.Playback.QueuedSinceStart, skipped);
        _saver.StartFrom(_list.Entries, _list.Queued, _list.Skipped, saved.Playback);
        (_savedEntries, _savedQueued, _savedSkipped, _savedPlaying, _savedState) = (_list.Entries, _list.Queued, _list.Skipped, _list.Playing, saved.Playback.State);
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
        if (_isResumedPaused && _startUp == StartUpMode.ResumePlayback && saved.Playback.State == SavedPlaybackState.Playing) _player.Play();
    }

    /// <summary>
    /// Opens the playing <paramref name="entry"/> paused at <paramref name="position"/>. When it cannot
    /// open or wait there, it stays stopped at its start, with no error: Play tries it again.
    /// </summary>
    private void OpenPaused(Entry entry, TimeSpan position)
    {
        if (new FileCheck().FindError(entry.Path) is not null) return;
        var opened = Wait(_player.OpenPausedAsync(entry.Path, position));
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
    /// list, and raises the change. Gives back what <see cref="DuplicateTracks.Report"/> asks for.
    /// </summary>
    private IReadOnlyList<TrackId> Add(IReadOnlyList<TrackId> tracks, DuplicateTracks duplicates, Action<IReadOnlyList<Entry>> add)
    {
        Entry[] entries = [.. CreateEntries(tracks).OfType<Entry>()];
        if (duplicates != DuplicateTracks.Add)
        {
            var tracksInList = _list.Entries.Select(entry => entry.Track).OfType<TrackId>().ToHashSet();
            var filesInList = _list.Entries.Where(entry => entry.Track is null).Select(entry => entry.Path).ToHashSet(PathKey.Comparer);
            var found = entries.ToLookup(entry => tracksInList.Contains(entry.Track!.Value) || filesInList.Contains(entry.Path));
            if (duplicates == DuplicateTracks.Report && found[true].Any()) return [.. found[true].Select(entry => entry.Track!.Value)];
            entries = [.. found[false]];
        }

        if (entries.Length == 0) return [];
        add(entries);
        Publish();
        return [];
    }

    /// <summary>How many Entries directly after the playing one are on its album; asked while nothing is queued.</summary>
    private int RestOfPlayingAlbum()
    {
        if (_list.Playing is not { } playing || AlbumsOf([playing])[0] is not { } album) return 0;
        var count = 0;
        foreach (var chunk in _list.Upcoming.Chunk(AlbumReadChunk))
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
            _player.Play();
            return;
        }

        _broken.Clear(); // what failed may be there again
        StartFirstPlayable(EntriesToPlay());
    }

    /// <summary>What Play tries while stopped: the playing Entry from its start (or the first to play), or after a stop that was asked for at its end, what follows it (if anything).</summary>
    private IEnumerable<Entry> EntriesToPlay() =>
        _playGoesOn && _list.Following.Any() ? _list.Following : _list.PlayingAndFollowing;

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
        var files = new FileCheck();
        PlayerError? playingFailed = null;
        var passed = 0;
        foreach (var entry in candidates)
        {
            var error = files.FindError(entry.Path);
            if (error is null)
            {
                var fields = FieldsOf(entry);
                var opened = Wait(_player.OpenAsync(entry.Path));
                _followFrom = opened.OpenId;
                error = opened.LastError;
                if (error is null || error.IsOfOutput)
                {
                    if (passed > 0) LogPassedOver(_logger, passed, passedOver!.Path, passedOver.Message);
                    _list.MoveTo(entry, goesBack?.Invoke(entry) ?? false, isChosen);
                    KeepPlayed();
                    _playing = new PlayingEntry(entry, fields);
                    _passedOver = passedOver;
                    _stopRequested = _isResumedPaused = false;
                    _playGoesOn = false;
                    _playerState = opened;
                    Publish();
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

    private void KeepPlayed()
    {
        if (_keepPlayed > 0) _list.KeepPlayed(_keepPlayed);
    }

    /// <summary>Stops at the list's playing Entry, which can play again unless it failed: after a pass that found nothing to play, or when that Entry is another now.</summary>
    private void StopAtPlaying(PlayerError? playingFailed = null, PlayerError? passedOver = null)
    {
        _list.LetGoOfRemoved();
        _player.Stop();
        _followFrom++; // what the player still raises is about files that are over
        var isSame = _playing?.Entry.Id == _list.Playing?.Id;
        if (!isSame) _playing = _list.Playing is { } playing ? new PlayingEntry(playing, FieldsOf(playing)) : null;
        _playerState = new PlayerSnapshot(
            _playing is null ? PlayerState.NoFile : PlayerState.Stopped,
            _playing?.Entry.Path,
            isSame ? _playerState.Duration : TimeSpan.Zero,
            TimeSpan.Zero,
            playingFailed ?? (isSame ? _playerState.LastError : null));
        _passedOver = passedOver;
    }

    /// <summary>Playback stopped by itself: clears stop after, and has Play go on past where it stopped.</summary>
    private void TakeStopAfter()
    {
        _playGoesOn = _list.StopAfter is not null;
        _list.SetStopAfter(null);
    }

    private FieldValues FieldsOf(Entry entry)
    {
        if (entry.Track is { } track && Wait(_library.ReadFieldsAsync([track], DisplayFields)).TryGetValue(track, out var found)) return found;
        return FileFieldsOf(entry);
    }

    /// <summary>The Fields from the file's tags, for one that the Library does not know: a file outside it, or a Track that left it.</summary>
    private FieldValues FileFieldsOf(Entry entry) => entry.FileFields ?? Wait(_library.ReadFileFieldsAsync(entry.Path));

    /// <summary>The <paramref name="fields"/> of each of <paramref name="entries"/>, in order, read from the Library in one go (more for a file that it does not know).</summary>
    private FieldValues[] FieldsOf(IReadOnlyList<Entry> entries, IReadOnlyList<FieldCode> fields)
    {
        var read = Wait(_library.ReadFieldsAsync([.. entries.Select(entry => entry.Track).OfType<TrackId>().Distinct()], fields));
        return [.. entries.Select(entry => entry.Track is { } track && read.TryGetValue(track, out var found) ? found : FileFieldsOf(entry))];
    }

    /// <summary>The album of each of <paramref name="entries"/>, in order; null for one without.</summary>
    private Album?[] AlbumsOf(IReadOnlyList<Entry> entries) => [.. FieldsOf(entries, Album.Fields).Select(Album.Of)];

    private void FollowPlayer(PlayerSnapshot snapshot)
    {
        // What the player raised before the last open came back is about another Entry, or already published.
        if (_playing is null || snapshot.OpenId < _followFrom || ReferenceEquals(snapshot, _playerState)) return;
        _playerState = snapshot;
        if (snapshot.State == PlayerState.Playing) _isResumedPaused = false;
        // A file that fails before the user played it does not start another.
        if (_stopRequested && !snapshot.IsPlayingOrPaused && IsPlayingRemoved)
        {
            StopAtPlaying();
            Publish();
        }
        else if (_stopRequested || _isResumedPaused) Publish();
        else if (snapshot.HasEnded) GoOnAfterEnd();
        else if (snapshot.LastError is { IsOfOutput: false } error) GoOnAfterBreak(_playing.Entry, error);
        else Publish();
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
        if (IsPlayingRemoved) StopAtPlaying();
        Publish();
    }

    /// <summary>Goes on after <paramref name="broken"/> failed while it played. An Entry that did so is not tried again on the way, or repeating a list of such files would never stop.</summary>
    private void GoOnAfterBreak(Entry broken, PlayerError error)
    {
        _broken.Add(broken.Id);
        StartFirstPlayable(_list.AfterEnd.Where(entry => !_broken.Contains(entry.Id)), error);
    }

    private void Publish()
    {
        var snapshot = new NowPlayingSnapshot(
            _list.Entries, _playing, _list.AfterPlaying, _playerState.State, _playerState.Duration, _playerState.Position, _playerState.LastError)
        {
            Queued = _list.Queued,
            Skipped = _list.Skipped,
            Upcoming = UpcomingNow(),
            PassedOver = _passedOver,
            Repeat = _list.Repeat,
            IsShuffled = _list.IsShuffled,
            StopAfter = _list.StopAfter?.Id,
            LastChange = _list.LastChange,
        };
        TimePositionSaves();
        Volatile.Write(ref _current, snapshot);
        Changed?.Invoke(this, snapshot);
        if (!ReferenceEquals(_list.Entries, _savedEntries) || !ReferenceEquals(_list.Queued, _savedQueued)
            || !ReferenceEquals(_list.Skipped, _savedSkipped) || !ReferenceEquals(_list.Playing, _savedPlaying) || PlaybackNow().State != _savedState) Save();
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
        var playback = PlaybackNow();
        (_savedEntries, _savedQueued, _savedSkipped, _savedPlaying, _savedState) = (_list.Entries, _list.Queued, _list.Skipped, _list.Playing, playback.State);
        _saver.Save(_list.Entries, _list.Queued, _list.Skipped, playback);
    }

    private SavedPlayback PlaybackNow()
    {
        var (state, position) = _playerState.State switch
        {
            PlayerState.Playing when !_stopRequested => (SavedPlaybackState.Playing, _playerState.Position),
            PlayerState.Paused when !_stopRequested => (SavedPlaybackState.Paused, _playerState.Position),
            _ => (SavedPlaybackState.Stopped, TimeSpan.Zero),
        };
        return new SavedPlayback(_list.PlayingIndex, _list.Playing?.Path, position, state) { QueuedSinceStart = _list.QueuedSinceStart, PlayGoesOn = _playGoesOn };
    }

    /// <summary>Waits for the Library or the player: this thread takes one command at a time, so nothing overtakes it.</summary>
    private static T Wait<T>(Task<T> task) => task.GetAwaiter().GetResult();

    // ------------------------------------------------------------------ any thread

    // Raised on Playback's thread.
    private void OnPlayerChanged(object? sender, PlayerSnapshot snapshot) => TryPost(() => FollowPlayer(snapshot));

    /// <summary>Queues <paramref name="command"/>; the task completes once it has run (or failed, which is logged), or at once after Dispose.</summary>
    private Task RunAsync(Action command) => RunAsync(() =>
    {
        command();
        return true;
    }, whenFailed: false);

    /// <summary>As the other overload, with what <paramref name="command"/> gives, or <paramref name="whenFailed"/> when it did not finish.</summary>
    private Task<T> RunAsync<T>(Func<T> command, T whenFailed)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!TryPost(() =>
            {
                var result = whenFailed;
                try { result = command(); }
                finally { done.SetResult(result); }
            }))
            done.SetResult(whenFailed);
        return done.Task;
    }

    private bool TryPost(Action action)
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
