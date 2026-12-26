using Kitara.Audio;
using Kitara.Audio.Tests;
using Kitara.Fields;
using Kitara.Library;
using Kitara.Tags;
using Kitara.Tags.Tests;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Playback.Tests;

/// <summary>
/// Queue Next, Queue Last and Queue Album Next through the public interface, with the real player
/// and Audio engine over capture output and a real <b>Library</b> in a temporary folder.
/// </summary>
public sealed class QueueingTests : IDisposable
{
    private readonly string _folder = TestMedia.TempFolder();
    private readonly string _music;
    private readonly CaptureAudioOutput _capture = new();
    private readonly AudioEngine _engine;
    private readonly Player _player;
    private readonly SqliteLibrary _library;
    private readonly NowPlaying _nowPlaying;
    private readonly NowPlayingRecorder _recorder;
    private readonly Dictionary<string, TrackId> _tracks = [];
    private readonly Dictionary<TrackId, string> _titles = [];

    public QueueingTests()
    {
        _music = Directory.CreateDirectory(Path.Combine(_folder, "music")).FullName;
        _engine = new AudioEngine(_capture, NullLogger<AudioEngine>.Instance);
        _player = new Player(_engine, NullLogger<Player>.Instance);
        _library = SqliteLibrary.Open(Path.Combine(_folder, "library"), new TagReader(), NullLogger<SqliteLibrary>.Instance);
        _nowPlaying = new NowPlaying(_player, _library, NullLogger<NowPlaying>.Instance);
        _recorder = new NowPlayingRecorder(_nowPlaying);
    }

    public void Dispose()
    {
        _recorder.Dispose();
        _nowPlaying.Dispose();
        _player.Dispose();
        _engine.Dispose();
        _capture.Dispose();
        _library.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    /// <summary>Adds a Track per title; the title's first letter names its album, unless <paramref name="album"/> says otherwise.</summary>
    private async Task AddAsync(IEnumerable<string> titles, Func<string, string?>? album = null)
    {
        uint number = 0;
        foreach (var title in titles)
        {
            TaggedMedia.Mp3(_music, title + ".mp3", new TestTags(Title: title, Artist: "Artist", Album: album is null ? title[..1] : album(title), TrackNo: ++number));
        }

        await _library.ScanAsync([_music], TestContext.Current.CancellationToken);
        var list = await _library.ReadTrackListAsync(new TrackListQuery([FieldCode.Title]), TestContext.Current.CancellationToken);
        for (var row = 0; row < list.Count; row++)
        {
            var title = list.Value(row, FieldCode.Title).Text!;
            _tracks[title] = list.TrackAt(row);
            _titles[list.TrackAt(row)] = title;
        }
    }

    private TrackId[] Tracks(params string[] titles) => [.. titles.Select(title => _tracks[title])];

    private Task PlayAsync(params string[] titles) => _nowPlaying.PlayNowAsync(Tracks(titles), 0);

    private string[] TitlesOf(IEnumerable<Entry> entries) => [.. entries.Select(entry => _titles[entry.Track!.Value])];

    private string[] List => TitlesOf(_nowPlaying.Current.Entries);

    private string[] Queued => TitlesOf(_nowPlaying.Current.Queued);

    private string? Playing => _nowPlaying.Current.Playing is { } playing ? _titles[playing.Entry.Track!.Value] : null;

    private void NextStarts(string title)
    {
        _nowPlaying.Next();
        _recorder.WaitFor(s => s.State == PlayerState.Playing && s.Playing!.Entry.Track == _tracks[title]);
        _recorder.Clear();
    }

    [Fact]
    public async Task Queue_next_goes_after_the_playing_entry_and_everything_queued_since_it_started()
    {
        await AddAsync(["A", "B", "C", "X", "Y", "Z", "W"]);
        await PlayAsync("A", "B", "C");

        await _nowPlaying.QueueNextAsync(Tracks("X", "Y"));
        Assert.Equal(["A", "X", "Y", "B", "C"], List);
        Assert.Equal(["X", "Y"], Queued);

        await _nowPlaying.QueueNextAsync(Tracks("Z"));
        Assert.Equal(["A", "X", "Y", "Z", "B", "C"], List);
        Assert.Equal(["X", "Y", "Z"], Queued);
        Assert.Equal("A", Playing);

        NextStarts("X");
        await _nowPlaying.QueueNextAsync(Tracks("W"));
        Assert.Equal(["A", "X", "W", "Y", "Z", "B", "C"], List);
        Assert.Equal(["W", "Y", "Z"], Queued);
        Assert.Equal(_nowPlaying.Current.Queued[0], _nowPlaying.Current.Next);

        foreach (var title in new[] { "W", "Y", "Z", "B", "C" }) NextStarts(title);
        Assert.Empty(Queued);
    }

    [Fact]
    public async Task Queue_last_goes_at_the_end_as_ordinary_entries()
    {
        await AddAsync(["A", "B", "X", "Y", "Z"]);
        await PlayAsync("A", "B");

        await _nowPlaying.QueueLastAsync(Tracks("Y", "X"));
        await _nowPlaying.QueueLastAsync(Tracks("Y"));
        Assert.Equal(["A", "B", "Y", "X", "Y"], List);
        Assert.Empty(Queued);
        Assert.Equal("A", Playing);

        // A Queue Last in between does not change where Queue Next puts Tracks.
        await _nowPlaying.QueueNextAsync(Tracks("X"));
        await _nowPlaying.QueueLastAsync(Tracks("B"));
        await _nowPlaying.QueueNextAsync(Tracks("Z"));
        Assert.Equal(["A", "X", "Z", "B", "Y", "X", "Y", "B"], List);
    }

    [Fact]
    public async Task Tracks_the_library_no_longer_has_are_not_queued()
    {
        await AddAsync(["A", "X"]);
        await PlayAsync("A");
        var gone = new TrackId(long.MaxValue);

        await _nowPlaying.QueueNextAsync([gone, _tracks["X"]]);
        await _nowPlaying.QueueLastAsync([gone]);
        await _nowPlaying.QueueAlbumNextAsync(gone);

        Assert.Equal(["A", "X"], List);
    }

    [Fact]
    public async Task Queueing_into_an_empty_list_starts_nothing_until_play()
    {
        await AddAsync(["A", "B", "X"]);

        await _nowPlaying.QueueLastAsync(Tracks("A", "B"));
        await _nowPlaying.QueueNextAsync(Tracks("X"));

        var now = _nowPlaying.Current;
        Assert.Equal(["X", "A", "B"], List);
        Assert.Equal(PlayerState.NoFile, now.State);
        Assert.Null(now.Playing);
        Assert.Equal(now.Entries[0], now.Next);
        Assert.True(now.CanPlay);

        _nowPlaying.TogglePlayPause();
        _recorder.WaitFor(s => s.State == PlayerState.Playing);
        Assert.Equal("X", Playing);
    }

    [Fact]
    public async Task Play_now_drops_what_was_queued()
    {
        await AddAsync(["A", "B", "X"]);
        await PlayAsync("A");
        await _nowPlaying.QueueNextAsync(Tracks("X"));

        await PlayAsync("B", "A");

        Assert.Equal(["B", "A"], List);
        Assert.Empty(Queued);
        Assert.Equal(_nowPlaying.Current.Entries[1], _nowPlaying.Current.Next);
    }

    [Fact]
    public async Task Queue_album_next_lets_the_playing_album_finish_first()
    {
        await AddAsync(["A1", "A2", "A3", "B1", "C1", "C2", "X"]);
        await PlayAsync("A1", "A2", "A3", "B1");

        await _nowPlaying.QueueAlbumNextAsync(_tracks["C2"]);
        Assert.Equal(["A1", "A2", "A3", "C1", "C2", "B1"], List);

        // What is queued next now goes after it.
        await _nowPlaying.QueueNextAsync(Tracks("X"));
        Assert.Equal(["A1", "A2", "A3", "C1", "C2", "X", "B1"], List);
        foreach (var title in new[] { "A2", "A3", "C1", "C2", "X", "B1" }) NextStarts(title);
    }

    [Fact]
    public async Task Queue_album_next_goes_after_what_is_queued_already()
    {
        await AddAsync(["A1", "A2", "B1", "C1", "C2", "X"]);
        await PlayAsync("A1", "A2", "B1");
        await _nowPlaying.QueueNextAsync(Tracks("X"));

        await _nowPlaying.QueueAlbumNextAsync(_tracks["C1"]);

        Assert.Equal(["A1", "X", "C1", "C2", "A2", "B1"], List);
        Assert.Equal(["X", "C1", "C2"], Queued);
    }

    [Fact]
    public async Task The_rest_of_a_long_playing_album_finishes_before_the_queued_album()
    {
        string[] album = [.. Enumerable.Range(100, 150).Select(i => "A" + i)];
        await AddAsync([.. album, "B1", "C1"]);
        await PlayAsync([.. album, "B1"]);

        await _nowPlaying.QueueAlbumNextAsync(_tracks["C1"]);

        Assert.Equal([.. album, "C1", "B1"], List);
    }

    [Fact]
    public async Task Tracks_without_an_album_are_not_one_album()
    {
        await AddAsync(["A", "B", "C1"], title => title == "C1" ? "C" : null);
        await PlayAsync("A", "B");

        await _nowPlaying.QueueAlbumNextAsync(_tracks["B"]);
        Assert.Equal(["A", "B"], List);

        await _nowPlaying.QueueAlbumNextAsync(_tracks["C1"]);
        Assert.Equal(["A", "C1", "B"], List);
    }

    private void PreviousStarts(string title)
    {
        _nowPlaying.Previous();
        _recorder.WaitFor(s => s.State == PlayerState.Playing && s.Playing!.Entry.Track == _tracks[title]);
        _recorder.Clear();
    }

    [Fact]
    public async Task Previous_from_a_queued_entry_puts_it_back_at_the_front_of_the_queue()
    {
        await AddAsync(["A", "B", "X", "Y", "Z"]);
        await PlayAsync("A", "B");
        await _nowPlaying.QueueNextAsync(Tracks("X", "Y", "Z"));
        NextStarts("X");
        NextStarts("Y");
        Assert.Equal(["Z"], Queued);

        PreviousStarts("X");
        Assert.Equal(["Y", "Z"], Queued);
        PreviousStarts("A");
        Assert.Equal(["X", "Y", "Z"], Queued);

        foreach (var title in new[] { "X", "Y", "Z", "B" }) NextStarts(title);
        Assert.Empty(Queued);
        PreviousStarts("Z");
        Assert.Empty(Queued); // B was never queued
        NextStarts("B");
    }

    [Fact]
    public async Task Next_album_uses_up_the_queued_entries_it_passes_over()
    {
        await AddAsync(["A1", "A2", "A3", "B1", "C1"]);
        await PlayAsync("A1", "C1");
        await _nowPlaying.QueueNextAsync(Tracks("A2", "B1", "A3"));

        _nowPlaying.NextAlbum();
        _recorder.WaitFor(s => s.State == PlayerState.Playing && s.Playing!.Entry.Track == _tracks["B1"]);
        Assert.Equal(["A3"], Queued);

        _recorder.Clear();
        _nowPlaying.NextAlbum(); // A3, still queued, is of another album than B1
        _recorder.WaitFor(s => s.State == PlayerState.Playing && s.Playing!.Entry.Track == _tracks["A3"]);
        NextStarts("C1");
        Assert.Equal(["A1", "A2", "B1", "A3", "C1"], List);
    }

    [Fact]
    public async Task Next_album_past_the_whole_queue_leaves_nothing_queued()
    {
        await AddAsync(["A1", "A2", "A3", "B1", "B2"]);
        await PlayAsync("A1", "B1", "B2");
        await _nowPlaying.QueueNextAsync(Tracks("A2", "A3"));

        _nowPlaying.NextAlbum();
        _recorder.WaitFor(s => s.State == PlayerState.Playing && s.Playing!.Entry.Track == _tracks["B1"]);

        Assert.Empty(Queued);
        NextStarts("B2");
    }

    [Fact]
    public async Task A_queued_entry_that_cannot_play_is_passed_over_once()
    {
        await AddAsync(["A", "B", "C", "X"]);
        await PlayAsync("A", "B", "C");
        await _nowPlaying.QueueNextAsync(Tracks("X"));
        File.Delete(Path.Combine(_music, "X.mp3"));

        NextStarts("B");
        Assert.Empty(Queued);
        NextStarts("C");
    }
}
