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
    private readonly EntryList _list = new();
    private PlayingEntry? _playing;
    private PlayerSnapshot _playerState = PlayerSnapshot.Empty;
    private bool _stopRequested; // since the last open: the player may end the file before it hears of the stop

    public NowPlaying(IPlayer player, ILibrary library, ILogger<NowPlaying> logger)
    {
        _player = player;
        _library = library;
        _logger = logger;
        _player.Changed += OnPlayerChanged;
        _thread = new Thread(Run) { IsBackground = true, Name = ThreadName };
        _thread.Start();
    }

    /// <summary>The <b>Fields</b> read for the playing <b>Entry</b> when it is a <b>Track</b>.</summary>
    public static IReadOnlyList<FieldCode> DisplayFields { get; } = [FieldCode.Title, FieldCode.Artist, FieldCode.Album];

    public NowPlayingSnapshot Current => Volatile.Read(ref _current);

    public event EventHandler<NowPlayingSnapshot>? Changed;

    public Task PlayNowAsync(IReadOnlyList<TrackId> tracks, int start)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(start, tracks.Count);
        return RunAsync(() => PlayTracks(tracks, start));
    }

    public Task PlayFileAsync(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return RunAsync(() =>
        {
            var entry = _list.Create(track: null, path, Wait(_library.ReadFileFieldsAsync(path)));
            _list.Replace([entry], entry);
            OpenPlaying();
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

    public void Next() => TryPost(PlayNext);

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
        var paths = Wait(_library.FindPathsAsync(tracks));
        if (!paths.ContainsKey(tracks[start])) return;
        var entries = new List<Entry>(tracks.Count);
        Entry? first = null;
        for (var i = 0; i < tracks.Count; i++)
        {
            if (!paths.TryGetValue(tracks[i], out var path)) continue;
            entries.Add(_list.Create(tracks[i], path));
            if (i == start) first = entries[^1];
        }

        _list.Replace([.. entries], first!);
        OpenPlaying();
    }

    /// <summary>Gives new Entries for <paramref name="tracks"/> to <paramref name="add"/>, which puts them in the list, and raises the change.</summary>
    private void Add(IReadOnlyList<TrackId> tracks, Action<IReadOnlyList<Entry>> add)
    {
        var paths = Wait(_library.FindPathsAsync(tracks));
        var entries = new List<Entry>(tracks.Count);
        foreach (var track in tracks)
        {
            if (paths.TryGetValue(track, out var path)) entries.Add(_list.Create(track, path));
        }

        if (entries.Count == 0) return;
        add(entries);
        Publish();
    }

    /// <summary>How many Entries directly after the playing one are on its album.</summary>
    private int RestOfPlayingAlbum()
    {
        if (_list.Playing is not { } playing || AlbumsOf([playing])[0] is not { } album) return 0;
        var count = 0;
        foreach (var chunk in _list.FollowingPlaying.Chunk(AlbumReadChunk))
        {
            var same = AlbumsOf(chunk).TakeWhile(other => other == album).Count();
            count += same;
            if (same < chunk.Length) break;
        }

        return count;
    }

    private AlbumKey?[] AlbumsOf(Entry[] entries)
    {
        var fields = Wait(_library.ReadFieldsAsync([.. entries.Select(entry => entry.Track).OfType<TrackId>()], AlbumKey.Fields));
        return [.. entries.Select(entry =>
            AlbumKey.Of(entry.FileFields ?? (entry.Track is { } track ? fields.GetValueOrDefault(track) : null) ?? FieldValues.Empty))];
    }

    private void PlayNext()
    {
        if (_list.AfterPlaying is not { } next) return;
        _list.MoveTo(next);
        OpenPlaying();
    }

    private void DoPlay()
    {
        if (!IsStopped) _player.Play();
        else if (_list.Playing is null) PlayNext();
        else if (_playerState.LastError is null) OpenPlaying(); // from the start
    }

    /// <summary>Opens the list's playing Entry in the player, which starts it, and raises the change.</summary>
    private void OpenPlaying()
    {
        var entry = _list.Playing!;
        _playing = new PlayingEntry(entry, FieldsOf(entry));
        _stopRequested = false;
        _playerState = Wait(_player.OpenAsync(entry.Path));
        Publish();
    }

    private FieldValues FieldsOf(Entry entry) =>
        entry.FileFields ?? (entry.Track is { } track ? Wait(_library.ReadFieldsAsync(track, DisplayFields)) : FieldValues.Empty);

    private void FollowPlayer(PlayerSnapshot snapshot)
    {
        // What the player raised before the last open came back is about another Entry, or already published.
        if (_playing is null || snapshot.OpenId < _playerState.OpenId || ReferenceEquals(snapshot, _playerState)) return;
        _playerState = snapshot;
        if (snapshot.HasEnded && !_stopRequested && _list.AfterPlaying is not null) PlayNext();
        else Publish();
    }

    private void Publish()
    {
        var snapshot = new NowPlayingSnapshot(
            _list.Entries, _playing, _list.AfterPlaying, _playerState.State, _playerState.Duration, _playerState.Position, _playerState.LastError)
        {
            Queued = _list.Queued,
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

    [LoggerMessage(Level = LogLevel.Error, Message = "A Now Playing command failed unexpectedly")]
    private static partial void LogCommandFailed(ILogger logger, Exception exception);
}
