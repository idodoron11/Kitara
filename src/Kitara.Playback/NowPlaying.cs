using System.Collections.Concurrent;
using Kitara.Fields;
using Kitara.Library;
using Microsoft.Extensions.Logging;

namespace Kitara.Playback;

/// <summary>
/// The product <see cref="INowPlaying"/>: runs the list's rules (<see cref="EntryList"/>) on its own
/// thread, over an <see cref="IPlayer"/> that plays the files and an <see cref="ILibrary"/> that
/// knows the <b>Tracks</b>. It owns neither; dispose it before both.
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
    private readonly EntryList _list = new();
    private PlayingEntry? _playing;
    private PlayerSnapshot _playerState = PlayerSnapshot.Empty;
    private PlayerError? _passedOver;
    private int _followFrom; // the first of the player's opens that is about the playing Entry
    private bool _stopRequested; // since the last open: the player may end the file before it hears of the stop

    /// <param name="random">What random picks come from; used on Now Playing's thread only.</param>
    public NowPlaying(IPlayer player, ILibrary library, ILogger<NowPlaying> logger, Random? random = null)
    {
        _random = random ?? Random.Shared;
        _player = player;
        _library = library;
        _logger = logger;
        _player.Changed += OnPlayerChanged;
        _thread = new Thread(Run) { IsBackground = true, Name = ThreadName };
        _thread.Start();
    }

    /// <summary>The <b>Fields</b> read for the playing <b>Entry</b> when it is a <b>Track</b>.</summary>
    public static IReadOnlyList<FieldCode> DisplayFields { get; } = [FieldCode.Title, FieldCode.Artist, FieldCode.Album];

    /// <summary>How far an <b>Entry</b> must have played for <see cref="Previous"/> to start it again instead of going back.</summary>
    public static TimeSpan RestartThreshold { get; } = TimeSpan.FromSeconds(20);

    public NowPlayingSnapshot Current => Volatile.Read(ref _current);

    public event EventHandler<NowPlayingSnapshot>? Changed;

    public Task PlayNowAsync(IReadOnlyList<TrackId> tracks, int start)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(start, tracks.Count);
        return RunAsync(() => PlayTracks(tracks, start));
    }

    public Task PlayRandomAsync(IReadOnlyList<TrackId> tracks)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        return RunAsync(() => PlayRandom(tracks));
    }

    public Task PlayFileAsync(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return RunAsync(() =>
        {
            var entry = _list.Create(track: null, path, Wait(_library.ReadFileFieldsAsync(path)));
            _list.Replace([entry], entry);
            StartFirstPlayable(_list.PlayingAndUpcoming);
        });
    }

    public Task QueueNextAsync(IReadOnlyList<TrackId> tracks)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        return RunAsync(() => Add(tracks, _list.QueueNext));
    }

    public Task QueueLastAsync(IReadOnlyList<TrackId> tracks)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        return RunAsync(() => Add(tracks, _list.QueueLast));
    }

    public Task QueueAlbumNextAsync(TrackId track) => RunAsync(() =>
    {
        var album = Wait(_library.FindAlbumTracksAsync(track));
        Add(album, entries => _list.QueueAlbumNext(entries, _list.Queued.Count == 0 ? RestOfPlayingAlbum() : 0));
    });

    public void Next() => TryPost(() => StartFirstPlayable(_list.Upcoming));

    public void Previous() => TryPost(() => StartFirstPlayable(
        IsPlaying && _playerState.Position > RestartThreshold ? _list.PlayingAndUpcoming : _list.Earlier));

    public void NextAlbum() => TryPost(() => StartFrom(_list.FindNextAlbum(AlbumsOf)));

    public void PreviousAlbum() => TryPost(() => StartFrom(_list.FindPreviousAlbum(AlbumsOf)));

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
    });

    public void Seek(TimeSpan position) => TryPost(() => _player.Seek(position));

    public void Dispose()
    {
        if (_queue.IsAddingCompleted) return;
        _player.Changed -= OnPlayerChanged;
        _queue.CompleteAdding();
        if (Thread.CurrentThread != _thread) _thread.Join();
    }

    // ------------------------------------------------------------------ Now Playing's thread

    private bool IsPlaying => !_stopRequested && _playerState.State == PlayerState.Playing;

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
    }

    private void PlayTracks(IReadOnlyList<TrackId> tracks, int start)
    {
        var entries = CreateEntries(tracks);
        if (entries[start] is not { } first) return;
        _list.Replace([.. entries.OfType<Entry>()], first);
        StartFirstPlayable(_list.PlayingAndUpcoming);
    }

    /// <summary>Gives new Entries for <paramref name="tracks"/> to <paramref name="add"/>, which puts them in the list, and raises the change.</summary>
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
        var picks = entries.ToArray();
        _random.Shuffle(picks);
        if (_list.Playing?.Track is { } playing && picks[0].Track == playing) (picks[0], picks[^1]) = (picks[^1], picks[0]);
        _list.Replace(entries, picks[0]);
        StartFirstPlayable(picks);
    }

    /// <summary>A new Entry for each of the <b>Tracks</b>; null for one the Library no longer has.</summary>
    private Entry?[] CreateEntries(IReadOnlyList<TrackId> tracks)
    {
        var paths = Wait(_library.FindPathsAsync(tracks));
        return [.. tracks.Select(track => paths.TryGetValue(track, out var path) ? _list.Create(track, path) : null)];
    }

    private void StartFrom(Entry? entry)
    {
        if (entry is not null) StartFirstPlayable(_list.StartingAt(entry));
    }

    private void DoPlay()
    {
        if (!IsStopped) _player.Play();
        else if (_playerState.LastError is null) StartFirstPlayable(_list.PlayingAndUpcoming); // from the start
    }

    /// <summary>
    /// Starts the first of <paramref name="candidates"/> that can play and makes it the playing
    /// <b>Entry</b>; does nothing without any. Entries whose file is missing, <b>Not accessible</b> or
    /// fails to open are passed over. When none can play, playback stops and the playing Entry stays.
    /// A failed output stops at the Entry it failed with: the others would fail too.
    /// </summary>
    /// <param name="passedOver">Why the playing Entry stopped playing, when that is what starts another.</param>
    private void StartFirstPlayable(IEnumerable<Entry> candidates, PlayerError? passedOver = null)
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
                    _list.MoveTo(entry);
                    _playing = new PlayingEntry(entry, fields);
                    _passedOver = passedOver;
                    _stopRequested = false;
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
        StopAtPlaying(playingFailed, passedOver);
    }

    /// <summary>After a pass that found nothing to play: stopped at the list's playing Entry, which can play again unless it failed.</summary>
    private void StopAtPlaying(PlayerError? playingFailed, PlayerError passedOver)
    {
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
        Publish();
    }

    private FieldValues FieldsOf(Entry entry) =>
        entry.FileFields ?? (entry.Track is { } track ? Wait(_library.ReadFieldsAsync(track, DisplayFields)) : FieldValues.Empty);

    /// <summary>The album of each of <paramref name="entries"/>, in order, read in one go; null for one without.</summary>
    private Album?[] AlbumsOf(IReadOnlyList<Entry> entries)
    {
        var fields = Wait(_library.ReadFieldsAsync([.. entries.Select(entry => entry.Track).OfType<TrackId>().Distinct()], Album.Fields));
        return [.. entries.Select(entry =>
            Album.Of(entry.FileFields ?? (entry.Track is { } track ? fields.GetValueOrDefault(track, FieldValues.Empty) : FieldValues.Empty)))];
    }

    private void FollowPlayer(PlayerSnapshot snapshot)
    {
        // What the player raised before the last open came back is about another Entry, or already published.
        if (_playing is null || snapshot.OpenId < _followFrom || ReferenceEquals(snapshot, _playerState)) return;
        _playerState = snapshot;
        if (_stopRequested) Publish();
        else if (snapshot.HasEnded && _list.AfterPlaying is not null) StartFirstPlayable(_list.Upcoming);
        else if (snapshot.LastError is { IsOfOutput: false } error) StartFirstPlayable(_list.Upcoming, error);
        else Publish();
    }

    private void Publish()
    {
        var snapshot = new NowPlayingSnapshot(
            _list.Entries, _playing, _list.AfterPlaying, _playerState.State, _playerState.Duration, _playerState.Position, _playerState.LastError)
        {
            Queued = _list.Queued,
            PassedOver = _passedOver,
        };
        Volatile.Write(ref _current, snapshot);
        Changed?.Invoke(this, snapshot);
    }

    /// <summary>Waits for the Library or the player: this thread takes one command at a time, so nothing overtakes it.</summary>
    private static T Wait<T>(Task<T> task) => task.GetAwaiter().GetResult();

    // ------------------------------------------------------------------ any thread

    // Raised on Playback's thread.
    private void OnPlayerChanged(object? sender, PlayerSnapshot snapshot) => TryPost(() => FollowPlayer(snapshot));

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
