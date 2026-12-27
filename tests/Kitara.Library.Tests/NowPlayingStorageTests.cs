using Kitara.Audio.Tests;
using Kitara.Fields;
using Kitara.Tags;
using Kitara.Tags.Tests;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Library.Tests;

/// <summary>The <b>Now Playing list</b> a <b>Library</b> keeps in its database across restarts.</summary>
public sealed class NowPlayingStorageTests : IDisposable
{
    private readonly string _root = TestMedia.TempFolder();
    private readonly string _libraryFolder;
    private readonly string _music;
    private SqliteLibrary? _library;

    public NowPlayingStorageTests()
    {
        _libraryFolder = Path.Combine(_root, "library");
        _music = Directory.CreateDirectory(Path.Combine(_root, "music")).FullName;
    }

    public void Dispose()
    {
        _library?.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    private SqliteLibrary Reopen()
    {
        _library?.Dispose();
        return _library = SqliteLibrary.Open(_libraryFolder, new TagReader(), NullLogger<SqliteLibrary>.Instance);
    }

    private async Task<IReadOnlyList<TrackId>> AddTracksAsync(params string[] titles)
    {
        foreach (var title in titles) TaggedMedia.Mp3(_music, title + ".mp3", new TestTags(Title: title));
        await _library!.ScanAsync([_music], TestContext.Current.CancellationToken);
        return (await _library.ReadTrackListAsync(new TrackListQuery([FieldCode.Title]), TestContext.Current.CancellationToken)).Tracks;
    }

    private Task<SavedNowPlaying> ReadAsync() => _library!.ReadNowPlayingAsync(TestContext.Current.CancellationToken);

    [Fact]
    public async Task A_new_library_has_an_empty_list_and_nothing_playing()
    {
        Reopen();

        var saved = await ReadAsync();

        Assert.Empty(saved.Entries);
        Assert.Equal(SavedPlayback.None, saved.Playback);
    }

    [Fact]
    public async Task The_list_and_the_playback_state_come_back_after_a_reopen()
    {
        Reopen();
        var tracks = await AddTracksAsync("One", "Two");
        SavedEntry[] entries =
        [
            new(tracks[1], Path.Combine(_music, "Two.mp3")),
            new(null, Path.Combine(_root, "outside שלום.flac")),
            new(tracks[0], Path.Combine(_music, "One.mp3"), CueTrack: 3),
            new(tracks[1], Path.Combine(_music, "Two.mp3")),
        ];
        var playback = new SavedPlayback(1, entries[1].Path, TimeSpan.FromSeconds(83.25), SavedPlaybackState.Playing) { QueuedSinceStart = 2, PlayGoesOn = true };

        await _library!.SaveNowPlayingAsync(new SavedNowPlaying(entries, playback));
        Reopen();

        var saved = await ReadAsync();
        Assert.Equal(entries, saved.Entries);
        Assert.Equal(playback, saved.Playback);
    }

    [Fact]
    public async Task Saving_a_list_replaces_the_one_before()
    {
        Reopen();
        await _library!.SaveNowPlayingAsync(new SavedNowPlaying(
            [new(null, "/a"), new(null, "/b"), new(null, "/c")],
            new SavedPlayback(2, "/c", TimeSpan.FromSeconds(1), SavedPlaybackState.Paused)));

        await _library.SaveNowPlayingAsync(new SavedNowPlaying([new(null, "/d")], SavedPlayback.None));

        var saved = await ReadAsync();
        Assert.Equal([new(null, "/d")], saved.Entries);
        Assert.Equal(SavedPlayback.None, saved.Playback);
    }

    [Fact]
    public async Task Saving_only_the_playback_state_keeps_the_list()
    {
        Reopen();
        SavedEntry[] entries = [new(null, "/a"), new(null, "/b")];
        await _library!.SaveNowPlayingAsync(new SavedNowPlaying(entries, SavedPlayback.None));
        var playback = new SavedPlayback(1, "/b", TimeSpan.FromSeconds(5), SavedPlaybackState.Paused);

        await _library.SavePlaybackAsync(playback);

        var saved = await ReadAsync();
        Assert.Equal(entries, saved.Entries);
        Assert.Equal(playback, saved.Playback);
    }

    [Fact]
    public async Task An_entry_whose_track_is_not_in_the_library_is_kept_as_a_file()
    {
        Reopen();
        var tracks = await AddTracksAsync("One");

        await _library!.SaveNowPlayingAsync(new SavedNowPlaying(
            [new(new TrackId(long.MaxValue), "/gone.mp3"), new(tracks[0], "/one.mp3")], SavedPlayback.None));

        Assert.Equal([new(null, "/gone.mp3"), new(tracks[0], "/one.mp3")], (await ReadAsync()).Entries);
    }

    [Fact]
    public async Task Saving_runs_on_the_writer_thread_and_does_not_hold_up_the_caller()
    {
        Reopen();
        using var writing = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        _library!.Changed += (_, _) => // raised on the writer thread, which it holds
        {
            writing.Set();
            release.Wait(TimeSpan.FromSeconds(20));
        };
        var adding = AddTracksAsync("One");
        Assert.True(writing.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));

        var saving = _library.SaveNowPlayingAsync(new SavedNowPlaying([new(null, "/a")], SavedPlayback.None));

        Assert.False(saving.IsCompleted);
        release.Set();
        await saving;
        await adding;
        Assert.Single((await ReadAsync()).Entries);
    }

    [Fact]
    public async Task A_version_1_database_is_upgraded_and_keeps_its_tracks()
    {
        Directory.CreateDirectory(_libraryFolder);
        using (var connection = new SqliteConnection($"Data Source={Path.Combine(_libraryFolder, "library.db")};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", "library-version-1.sql"));
            command.ExecuteNonQuery();
        }

        Reopen();

        var tracks = await _library!.ReadTrackListAsync(new TrackListQuery([FieldCode.Title]), TestContext.Current.CancellationToken);
        Assert.Equal([new TrackId(7)], tracks.Tracks);
        Assert.Equal("One", tracks.Value(0, FieldCode.Title).Text);
        Assert.Empty((await ReadAsync()).Entries);
        var list = new SavedNowPlaying([new(new TrackId(7), "/MUSIC/ONE.MP3")], new SavedPlayback(0, "/MUSIC/ONE.MP3", TimeSpan.Zero, SavedPlaybackState.Stopped));
        await _library.SaveNowPlayingAsync(list);
        Reopen(); // the upgraded database opens again as it is
        Assert.Equal(list.Entries, (await ReadAsync()).Entries);
        Assert.Equal(list.Playback, (await ReadAsync()).Playback);
    }

    [Fact]
    public async Task Entries_can_be_removed_from_the_saved_list_again_and_again()
    {
        Reopen();
        SavedEntry[] entries = [.. "abcdefg".Select(letter => new SavedEntry(null, "/" + letter))];
        await _library!.SaveNowPlayingAsync(new SavedNowPlaying(entries, SavedPlayback.None) { Queued = [5, 4], Skipped = [0, 6] });

        var playback = new SavedPlayback(2, "/e", TimeSpan.FromSeconds(1), SavedPlaybackState.Playing);
        await _library.SaveRemovedAsync([0, 3], queued: [3, 2], skipped: [4], playback);

        var saved = await ReadAsync();
        Assert.Equal(["/b", "/c", "/e", "/f", "/g"], saved.Entries.Select(entry => entry.Path));
        Assert.Equal([3, 2], saved.Queued);
        Assert.Equal([4], saved.Skipped);
        Assert.Equal(playback, saved.Playback);

        await _library.SaveRemovedAsync([0, 2, 4], queued: [], skipped: [], SavedPlayback.None); // places as the list is now
        saved = await ReadAsync();
        Assert.Equal(["/c", "/f"], saved.Entries.Select(entry => entry.Path));
        Assert.Empty(saved.Queued);
        Assert.Empty(saved.Skipped);
        Assert.Equal(SavedPlayback.None, saved.Playback);

        await _library.SaveNowPlayingAsync(new SavedNowPlaying(entries, SavedPlayback.None));
        Assert.Equal(entries, (await ReadAsync()).Entries);
    }

    [Fact]
    public async Task The_queued_entries_come_back_in_play_order_and_can_be_saved_without_the_list()
    {
        Reopen();
        SavedEntry[] entries = [new(null, "/a"), new(null, "/b"), new(null, "/c")];
        await _library!.SaveNowPlayingAsync(new SavedNowPlaying(entries, SavedPlayback.None) { Queued = [2, 1] });
        Reopen();
        Assert.Equal([2, 1], (await ReadAsync()).Queued);

        var playback = new SavedPlayback(2, "/c", TimeSpan.FromSeconds(1), SavedPlaybackState.Playing);
        await _library!.SaveQueuedAsync([1], playback);
        var saved = await ReadAsync();
        Assert.Equal([1], saved.Queued);
        Assert.Equal(playback, saved.Playback);
        Assert.Equal(entries, saved.Entries);

        await _library.SavePlaybackAsync(SavedPlayback.None);
        Assert.Equal([1], (await ReadAsync()).Queued);
        await _library.SaveNowPlayingAsync(new SavedNowPlaying(entries, SavedPlayback.None));
        Assert.Empty((await ReadAsync()).Queued);
    }

    [Fact]
    public async Task The_skip_list_comes_back_and_can_be_saved_without_the_list()
    {
        Reopen();
        SavedEntry[] entries = [new(null, "/a"), new(null, "/b"), new(null, "/c")];
        await _library!.SaveNowPlayingAsync(new SavedNowPlaying(entries, SavedPlayback.None) { Queued = [1], Skipped = [0, 2] });
        Reopen();
        Assert.Equal([0, 2], (await ReadAsync()).Skipped);

        var playback = new SavedPlayback(2, "/c", TimeSpan.FromSeconds(1), SavedPlaybackState.Playing);
        await _library!.SaveSkippedAsync([2], playback);
        var saved = await ReadAsync();
        Assert.Equal([2], saved.Skipped);
        Assert.Equal([1], saved.Queued);
        Assert.Equal(playback, saved.Playback);
        Assert.Equal(entries, saved.Entries);

        await _library.SaveQueuedAsync([], playback);
        Assert.Equal([2], (await ReadAsync()).Skipped);
        await _library.SaveNowPlayingAsync(new SavedNowPlaying(entries, SavedPlayback.None));
        Assert.Empty((await ReadAsync()).Skipped);
    }
}
