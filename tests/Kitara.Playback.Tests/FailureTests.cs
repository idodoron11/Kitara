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
/// What plays once a file or the output has failed: through the public interface, with a scripted
/// player and a real <b>Library</b> in a temporary folder.
/// </summary>
public sealed class FailureTests : IDisposable
{
    private readonly string _folder = TestMedia.TempFolder();
    private readonly string _music;
    private readonly ScriptedPlayer _player = new();
    private readonly SqliteLibrary _library;
    private readonly NowPlaying _nowPlaying;
    private readonly Dictionary<char, TrackId> _tracks = [];

    public FailureTests()
    {
        _music = Directory.CreateDirectory(Path.Combine(_folder, "music")).FullName;
        _library = SqliteLibrary.Open(Path.Combine(_folder, "library"), new TagReader(), NullLogger<SqliteLibrary>.Instance);
        foreach (var title in "ABCDEF") TaggedMedia.Mp3(_music, title + ".mp3", new TestTags(Title: title.ToString(), Artist: "Artist", Album: "AABBCC"["ABCDEF".IndexOf(title, StringComparison.Ordinal)].ToString()));
        _library.ScanAsync([_music]).GetAwaiter().GetResult();
        var list = _library.ReadTrackListAsync(new TrackListQuery([FieldCode.Title])).GetAwaiter().GetResult();
        for (var row = 0; row < list.Count; row++) _tracks[list.Value(row, FieldCode.Title).Text![0]] = list.TrackAt(row);
        _nowPlaying = new NowPlaying(_player, _library, NullLogger<NowPlaying>.Instance, new Random(1));
    }

    public void Dispose()
    {
        _nowPlaying.Dispose();
        _library.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    private NowPlayingSnapshot Now => _nowPlaying.Current;

    private static string Titled(IEnumerable<Entry> entries) => string.Concat(entries.Select(entry => Path.GetFileNameWithoutExtension(entry.Path)));

    /// <summary>What Now Playing says plays; it has to be what the player plays.</summary>
    private string? Playing
    {
        get
        {
            Assert.Equal(PlayerState.Playing, Now.State);
            Assert.Equal(_player.Current.Path, Now.Playing!.Entry.Path);
            return Titled([Now.Playing.Entry]);
        }
    }

    private Task PlayAsync(string titles, char start) =>
        _nowPlaying.PlayNowAsync([.. titles.Select(title => _tracks[title])], titles.IndexOf(start, StringComparison.Ordinal));

    /// <summary>Runs <paramref name="action"/> and waits until what it led to has run.</summary>
    private async Task DoAsync(Action action)
    {
        action();
        await _nowPlaying.QueueLastAsync([]); // the command
        await _nowPlaying.QueueLastAsync([]); // what the player raised meanwhile
    }

    private void Lose(string titles)
    {
        foreach (var title in titles) File.Move(Path.Combine(_music, title + ".mp3"), Path.Combine(_music, title + ".gone"));
    }

    private void BringBack(string titles)
    {
        foreach (var title in titles) File.Move(Path.Combine(_music, title + ".gone"), Path.Combine(_music, title + ".mp3"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Previous_that_would_start_the_playing_entry_again_moves_on_when_its_file_is_gone(bool shuffled)
    {
        await PlayAsync("ABC", 'B');
        await DoAsync(() => _nowPlaying.SetShuffle(shuffled));
        await DoAsync(() => _nowPlaying.Seek(TimeSpan.FromSeconds(25)));
        var upcoming = Titled(Now.Upcoming);
        Lose("B");

        await DoAsync(_nowPlaying.Previous);

        Assert.Equal(upcoming[..1], Playing);
        Assert.Equal(upcoming[1..], Titled(Now.Upcoming));
    }

    [Fact]
    public async Task Previous_that_moves_on_to_a_queued_entry_uses_it_up()
    {
        await PlayAsync("ABC", 'B');
        await _nowPlaying.QueueNextAsync([_tracks['D'], _tracks['E']]);
        await DoAsync(() => _nowPlaying.Seek(TimeSpan.FromSeconds(25)));
        Lose("B");

        await DoAsync(_nowPlaying.Previous);

        Assert.Equal("D", Playing);
        Assert.Equal("E", Titled(Now.Queued));
        Assert.Equal("EC", Titled(Now.Upcoming));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Previous_album_moves_on_when_nothing_up_to_the_playing_entry_is_there(bool shuffled)
    {
        await PlayAsync("ABCDEF", 'A');
        await DoAsync(() => _nowPlaying.SetShuffle(shuffled));
        while (Now.Playing!.Entry.Path[^5] is 'A' or 'B') await DoAsync(_nowPlaying.Next);
        var upcoming = Titled(Now.Upcoming);
        Lose(string.Concat("ABCDEF".Except(upcoming)));
        if (shuffled) Lose(upcoming.Contains('B', StringComparison.Ordinal) ? "B" : "");

        await DoAsync(_nowPlaying.PreviousAlbum);

        var left = upcoming.Replace("B", "", StringComparison.Ordinal);
        Assert.Equal(left[..1], Playing);
        Assert.Equal(upcoming[(upcoming.IndexOf(left[0], StringComparison.Ordinal) + 1)..], Titled(Now.Upcoming));
    }
}
