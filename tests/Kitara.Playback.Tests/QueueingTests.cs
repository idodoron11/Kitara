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
}
