using Kitara.Audio.Tests;
using Kitara.Fields;
using Kitara.Tags;
using Kitara.Tags.Tests;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Library.Tests;

/// <summary>
/// The <b>Library</b> through its public interface, over a real SQLite database, the real Tags
/// module and real files in a temporary folder.
/// </summary>
public sealed class LibraryTests : IDisposable
{
    private static readonly FieldCode[] ListFields = [FieldCode.Artist, FieldCode.Title, FieldCode.Album, FieldCode.FilePath];

    private readonly string _root = TestMedia.TempFolder();
    private readonly string _libraryFolder;
    private readonly string _music;
    private SqliteLibrary? _library;

    public LibraryTests()
    {
        _libraryFolder = Path.Combine(_root, "library");
        _music = Directory.CreateDirectory(Path.Combine(_root, "music")).FullName;
    }

    private SqliteLibrary Library => _library ??= SqliteLibrary.Open(_libraryFolder, new TagReader(), NullLogger<SqliteLibrary>.Instance);

    public void Dispose()
    {
        _library?.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void Opening_a_new_folder_creates_the_library_database()
    {
        Assert.False(Directory.Exists(_libraryFolder));

        _ = Library;

        Assert.True(File.Exists(Path.Combine(_libraryFolder, "library.db")));
        Assert.Equal(_libraryFolder, Library.Folder);
    }

    [Fact]
    public async Task A_new_library_lists_no_tracks()
    {
        var list = await Library.ReadTrackListAsync(new TrackListQuery(ListFields), TestContext.Current.CancellationToken);

        Assert.Equal(0, list.Count);
    }

    [Fact]
    public async Task A_scan_adds_exactly_the_qualifying_files_under_the_folder_linked_in_place()
    {
        var top = TaggedMedia.Mp3(_music, "top.mp3", new TestTags(Title: "Top"));
        var deep = TaggedMedia.Flac(Directory.CreateDirectory(Path.Combine(_music, "a", "b")).FullName, "deep.flac", new TestTags(Title: "Deep"));
        var upper = TaggedMedia.Mp3(_music, "UPPER.MP3", new TestTags(Title: "Upper"));
        Junk("small.mp3", 10 * 1024);       // under 20 KB
        Junk("cover.jpg", 40 * 1024);       // not audio
        Junk("booklet.pdf", 40 * 1024);
        Junk("album.cue", 40 * 1024);
        Junk("album.m3u", 40 * 1024);
        Junk("clip.mp4", 40 * 1024);        // video
        Junk("Track01.cda", 40 * 1024);     // CD tracks are never scanned
        Junk("radio.asx", 40 * 1024);       // nor streams

        var summary = await Library.ScanAsync([_music], TestContext.Current.CancellationToken);

        var list = await Library.ReadTrackListAsync(new TrackListQuery(ListFields), TestContext.Current.CancellationToken);
        Assert.Equal(new[] { deep, top, upper }.Order(StringComparer.Ordinal), Paths(list).Order(StringComparer.Ordinal));
        Assert.Equal(3, summary.Added);
        Assert.Equal(0, summary.Unreadable);
    }

    [Fact]
    public async Task Files_added_one_by_one_follow_the_scan_rules()
    {
        var song = TaggedMedia.Mp3(_music, "song.mp3", new TestTags(Title: "Song"));
        var other = TaggedMedia.Flac(_music, "other.flac", new TestTags(Title: "Other"));
        TaggedMedia.Mp3(_music, "not-named.mp3", new TestTags(Title: "Not named"));
        string[] skipped =
        [
            Junk("small.mp3", 10 * 1024),       // under 20 KB
            Junk("cover.jpg", 40 * 1024),       // not audio
            Junk("Track01.cda", 40 * 1024),     // CD tracks are never scanned
            Junk("radio.asx", 40 * 1024),       // nor streams
        ];

        var summary = await Library.ScanAsync([song, other, .. skipped, song], TestContext.Current.CancellationToken);

        // The track list shows the Music Section only, so a listed file was put in Music.
        var list = await Library.ReadTrackListAsync(new TrackListQuery(ListFields), TestContext.Current.CancellationToken);
        Assert.Equal(new[] { other, song }.Order(StringComparer.Ordinal), Paths(list).Order(StringComparer.Ordinal));
        Assert.Equal(2, summary.Added);
    }

    [Fact]
    public async Task A_scanned_track_holds_its_tags_and_audio_properties()
    {
        var path = TaggedMedia.Flac(_music, "song.flac", new TestTags(Title: "Song", Artist: "Singer", Album: "Record", Year: 1999, Genre: "Pop"));
        await Library.ScanAsync([_music], TestContext.Current.CancellationToken);

        var list = await Library.ReadTrackListAsync(
            new TrackListQuery([FieldCode.Title, FieldCode.Artist, FieldCode.Album, FieldCode.Year, FieldCode.Genre, FieldCode.FileDuration, FieldCode.FilePath]),
            TestContext.Current.CancellationToken);

        Assert.Equal(1, list.Count);
        Assert.Equal("Song", list.Value(0, FieldCode.Title).Text);
        Assert.Equal("Singer", list.Value(0, FieldCode.Artist).Text);
        Assert.Equal("Record", list.Value(0, FieldCode.Album).Text);
        Assert.Equal(new DateTime(1999, 1, 1), list.Value(0, FieldCode.Year).Date);
        Assert.Equal("Pop", list.Value(0, FieldCode.Genre).Text);
        Assert.InRange(list.Value(0, FieldCode.FileDuration).Time!.Value.TotalSeconds, 2.99, 3.01);
        Assert.Equal(path, list.Value(0, FieldCode.FilePath).Text);
    }

    [Fact]
    public async Task The_track_list_is_sorted_by_artist_then_album_disc_track_and_path()
    {
        // Written in scrambled order; names give the expected position.
        Track("6.mp3", "Beta", "Xylo", disc: 2, track: 1);
        Track("4.mp3", "Beta", "Xylo", disc: 1, track: 2);
        Track("1.mp3", "alpha", "Zed", disc: 0, track: 9);   // artist order ignores case
        Track("3.mp3", "Beta", "Xylo", disc: 1, track: 1);
        Track("2.mp3", "Beta", "Wave", disc: 3, track: 3);
        Track("5b.mp3", "Beta", "Xylo", disc: 1, track: 3);
        Track("5a.mp3", "Beta", "Xylo", disc: 1, track: 3);  // same tags as 5b: path decides
        Track("0.mp3", null, "Any", disc: 0, track: 0);      // no artist sorts first

        await Library.ScanAsync([_music], TestContext.Current.CancellationToken);
        var list = await Library.ReadTrackListAsync(new TrackListQuery(ListFields), TestContext.Current.CancellationToken);

        Assert.Equal(
            ["0.mp3", "1.mp3", "2.mp3", "3.mp3", "4.mp3", "5a.mp3", "5b.mp3", "6.mp3"],
            Paths(list).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Tracks_tied_on_every_tag_are_ordered_by_path_even_when_the_list_does_not_show_it()
    {
        // Written so the read order differs from the path order.
        foreach (var name in new[] { "d.mp3", "B.mp3", "c.mp3", "a.mp3" }) Track(name, "Same", "Same", disc: 1, track: 1);
        Track("0.mp3", "Same", "Same", disc: 1, track: 2);

        await Library.ScanAsync([_music], TestContext.Current.CancellationToken);
        var list = await Library.ReadTrackListAsync(new TrackListQuery([FieldCode.Title]), TestContext.Current.CancellationToken);

        // The test helper titles each track with its file name.
        Assert.Equal(
            ["a.mp3", "B.mp3", "c.mp3", "d.mp3", "0.mp3"],
            Enumerable.Range(0, list.Count).Select(row => list.Value(row, FieldCode.Title).Text));
    }

    [Fact]
    public async Task A_track_list_gives_each_field_its_distinct_values_in_sort_order_with_a_rank_per_track()
    {
        Track("a.mp3", "Beta", "One", disc: 0, track: 1);
        Track("b.mp3", "Alpha", "Two", disc: 0, track: 1);
        Track("c.mp3", "Beta", "Three", disc: 0, track: 2);
        await Library.ScanAsync([_music], TestContext.Current.CancellationToken);

        var list = await Library.ReadTrackListAsync(new TrackListQuery(ListFields), TestContext.Current.CancellationToken);

        var artists = list.Pool(FieldCode.Artist);
        Assert.Equal(["Alpha", "Beta"], artists.Values.Select(v => v.Text));
        Assert.Equal([0, 1, 1], Enumerable.Range(0, list.Count).Select(artists.RankAt));
        Assert.Equal(["Two", "One", "Three"], Enumerable.Range(0, list.Count).Select(row => list.Value(row, FieldCode.Album).Text));
    }

    [Fact]
    public async Task Number_and_date_pools_are_in_value_order_with_no_value_first_and_case_variants_stay_distinct_values()
    {
        TaggedMedia.Mp3(_music, "a.mp3", new TestTags(Title: "a", Artist: "beta", Year: 2001, TrackNo: 10));
        TaggedMedia.Mp3(_music, "b.mp3", new TestTags(Title: "b", Artist: "Beta", Year: 1999, TrackNo: 9));
        TaggedMedia.Mp3(_music, "c.mp3", new TestTags(Title: "c", Artist: "Alpha", TrackNo: 2));
        await Library.ScanAsync([_music], TestContext.Current.CancellationToken);

        var list = await Library.ReadTrackListAsync(
            new TrackListQuery([FieldCode.Artist, FieldCode.Year, FieldCode.TrackNo, FieldCode.Title]), TestContext.Current.CancellationToken);

        // "beta" and "Beta" sort as one artist, so the track number orders them.
        Assert.Equal(["c", "b", "a"], Enumerable.Range(0, list.Count).Select(row => list.Value(row, FieldCode.Title).Text));
        var years = list.Pool(FieldCode.Year);
        Assert.Equal([null, 1999, 2001], years.Values.Select(v => v.Date?.Year));
        Assert.Equal([0, 1, 2], Enumerable.Range(0, list.Count).Select(years.RankAt));
        var numbers = list.Pool(FieldCode.TrackNo);
        Assert.Equal([2.0, 9, 10], numbers.Values.Select(v => v.Number!.Value));
        Assert.Equal([0, 1, 2], Enumerable.Range(0, list.Count).Select(numbers.RankAt));
        var artists = list.Pool(FieldCode.Artist);
        Assert.Equal("Alpha", artists.Values[0].Text);
        Assert.Equal(["Beta", "beta"], artists.Values.Skip(1).Select(v => v.Text!).Order(StringComparer.Ordinal));
        Assert.Equal(["Beta", "beta"], new[] { artists.ValueAt(1).Text!, artists.ValueAt(2).Text! });
    }

    [Fact]
    public async Task A_tracks_path_is_found_by_its_id()
    {
        var path = Track("song.mp3", "Artist", "Album", disc: 0, track: 1);
        await Library.ScanAsync([_music], TestContext.Current.CancellationToken);
        var list = await Library.ReadTrackListAsync(new TrackListQuery([FieldCode.Title]), TestContext.Current.CancellationToken);

        var unknown = new TrackId(long.MaxValue);
        var paths = await Library.FindPathsAsync([list.TrackAt(0), unknown], TestContext.Current.CancellationToken);
        Assert.Equal(path, paths[list.TrackAt(0)]);
        Assert.False(paths.ContainsKey(unknown));
    }

    [Fact]
    public async Task The_fields_of_one_track_are_read_with_every_value_of_a_list()
    {
        TaggedMedia.Edit(TaggedMedia.Mp3(_music, "song.mp3", new TestTags(Title: "Song", Album: "Album")), file => file.Tag.Performers = ["First", "Second"]);
        await Library.ScanAsync([_music], TestContext.Current.CancellationToken);
        var list = await Library.ReadTrackListAsync(new TrackListQuery([FieldCode.Title]), TestContext.Current.CancellationToken);

        var fields = await Library.ReadFieldsAsync(list.TrackAt(0), [FieldCode.Title, FieldCode.Artist, FieldCode.Genre], TestContext.Current.CancellationToken);

        Assert.Equal("Song", fields[FieldCode.Title].Text);
        Assert.Equal(["First", "Second"], fields.GetList(FieldCode.Artist).Select(value => value.Text));
        Assert.True(fields[FieldCode.Genre].IsEmpty);
        Assert.True(fields[FieldCode.Album].IsEmpty, "only the fields asked for are read");
        Assert.Equal(0, (await Library.ReadFieldsAsync(new TrackId(long.MaxValue), [FieldCode.Title], TestContext.Current.CancellationToken)).Count);
    }

    [Fact]
    public async Task The_fields_of_many_tracks_are_read_at_once_without_those_the_library_does_not_have()
    {
        TaggedMedia.Mp3(_music, "one.mp3", new TestTags(Title: "One", Album: "A"));
        TaggedMedia.Mp3(_music, "two.mp3", new TestTags(Title: "Two", Album: "B"));
        await Library.ScanAsync([_music], TestContext.Current.CancellationToken);
        var tracks = (await Library.ReadTrackListAsync(new TrackListQuery([FieldCode.Title]), TestContext.Current.CancellationToken)).Tracks;
        var unknown = new TrackId(long.MaxValue);

        var fields = await Library.ReadFieldsAsync([tracks[1], unknown, tracks[0], tracks[1]], [FieldCode.Title, FieldCode.Album], TestContext.Current.CancellationToken);

        Assert.Equal(2, fields.Count);
        Assert.Equal(["One", "A"], new[] { FieldCode.Title, FieldCode.Album }.Select(code => fields[tracks[0]][code].Text));
        Assert.Equal(["Two", "B"], new[] { FieldCode.Title, FieldCode.Album }.Select(code => fields[tracks[1]][code].Text));
    }

    [Fact]
    public async Task Fields_and_paths_of_a_big_list_are_those_of_a_small_one()
    {
        string[] files = ["one", "two", "three"];
        foreach (var name in files) TaggedMedia.Mp3(_music, name + ".mp3", new TestTags(Title: name, Album: "Shared"));
        await Library.ScanAsync([_music], TestContext.Current.CancellationToken);
        var tracks = (await Library.ReadTrackListAsync(new TrackListQuery([FieldCode.Title]), TestContext.Current.CancellationToken)).Tracks;
        // Enough ids for several reads: the Tracks far apart, among many the Library does not have.
        TrackId[] many = [.. tracks.SelectMany((track, place) => Enumerable.Range(0, 4_000).Select(i => new TrackId(1_000_000 + (place * 10_000) + i)).Prepend(track)), tracks[0]];

        var fields = await Library.ReadFieldsAsync(many, [FieldCode.Title, FieldCode.Album, FieldCode.Title], TestContext.Current.CancellationToken);
        var paths = await Library.FindPathsAsync(many, TestContext.Current.CancellationToken);

        Assert.Equal(files.Order(), fields.Values.Select(values => values[FieldCode.Title].Text!).Order());
        Assert.All(fields.Values, values => Assert.Equal((2, "Shared"), (values.Count, values[FieldCode.Album].Text)));
        Assert.Equal(tracks.ToHashSet(), paths.Keys.ToHashSet());
        Assert.All(fields, pair => Assert.Equal(Path.Combine(_music, pair.Value[FieldCode.Title].Text + ".mp3"), paths[pair.Key]));
    }

    [Fact]
    public async Task The_fields_of_all_tracks_are_read_in_the_order_they_were_added()
    {
        FieldCode[] codes = [FieldCode.Title, FieldCode.FilePath];
        Assert.Empty(await Library.ReadAllFieldsAsync(codes, TestContext.Current.CancellationToken));
        string[] added = [.. new[] { "c", "a", "d", "b", "e", "f" }.Select(name => TaggedMedia.Mp3(_music, name + ".mp3", new TestTags(Title: name)))];
        foreach (var path in added) await Library.ScanAsync([path], TestContext.Current.CancellationToken);

        var all = await Library.ReadAllFieldsAsync(codes, TestContext.Current.CancellationToken);

        Assert.Equal(added, all.Select(track => track.Value[FieldCode.FilePath].Text));
        Assert.Equal(["c", "a", "d", "b", "e", "f"], all.Select(track => track.Value[FieldCode.Title].Text));
        var found = await Library.FindPathsAsync([.. all.Select(track => track.Key)], TestContext.Current.CancellationToken);
        Assert.All(all, track => Assert.Equal(found[track.Key], track.Value[FieldCode.FilePath].Text));
    }

    [Fact]
    public async Task An_albums_tracks_are_those_with_its_name_and_album_artist_in_disc_and_track_order()
    {
        void Add(string title, string? album, string artist, string? albumArtist, uint disc, uint track) =>
            TaggedMedia.Mp3(_music, title + ".mp3", new TestTags(Title: title, Artist: artist, Album: album, AlbumArtist: albumArtist, DiscNo: disc, TrackNo: track));
        Add("Second disc", "Hits", "Someone", "Various", 2, 1);
        Add("Later", "HITS", "Another", "various", 1, 10); // the same whatever the letter case
        Add("First", "Hits", "Someone", "Various", 1, 2);
        Add("Other artist's", "Hits", "Someone", null, 1, 1); // no album artist: its artist stands in
        Add("Loose", null, "Someone", "Various", 1, 1);
        Add("Other album", "Misses", "Someone", "Various", 1, 1);
        await Library.ScanAsync([_music], TestContext.Current.CancellationToken);
        var list = await Library.ReadTrackListAsync(new TrackListQuery([FieldCode.Title]), TestContext.Current.CancellationToken);
        var titles = Enumerable.Range(0, list.Count).ToDictionary(list.TrackAt, row => list.Value(row, FieldCode.Title).Text!);
        async Task<string[]> AlbumOf(string title) =>
            [.. (await Library.FindAlbumTracksAsync(titles.Single(t => t.Value == title).Key, TestContext.Current.CancellationToken)).Select(track => titles[track])];

        Assert.Equal(["First", "Later", "Second disc"], await AlbumOf("Later"));
        Assert.Equal(["Other artist's"], await AlbumOf("Other artist's"));
        Assert.Empty(await AlbumOf("Loose"));
        Assert.Empty(await Library.FindAlbumTracksAsync(new TrackId(long.MaxValue), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_files_fields_are_read_without_adding_it_and_a_file_without_a_title_has_none()
    {
        var tagged = TaggedMedia.Mp3(_music, "tagged.mp3", new TestTags(Title: "Song", Artist: "Artist"));
        var untagged = TaggedMedia.Tone(_music, "untagged.wav");

        var fields = await Library.ReadFileFieldsAsync(tagged, TestContext.Current.CancellationToken);

        Assert.Equal("Song", fields[FieldCode.Title].Text);
        Assert.Equal("Artist", fields[FieldCode.Artist].Text);
        Assert.Equal(3, fields[FieldCode.FileDuration].Time!.Value.TotalSeconds, 0.2);
        Assert.True((await Library.ReadFileFieldsAsync(untagged, TestContext.Current.CancellationToken))[FieldCode.Title].IsEmpty);
        Assert.Equal(0, (await Library.ReadFileFieldsAsync(Path.Combine(_music, "missing.mp3"), TestContext.Current.CancellationToken)).Count);
        Assert.Equal(0, (await Library.ReadTrackListAsync(new TrackListQuery([FieldCode.Title]), TestContext.Current.CancellationToken)).Count);
    }

    [Fact]
    public async Task A_scan_raises_a_change_event_for_the_tracks_it_added()
    {
        Track("one.mp3", "A", "B", disc: 0, track: 1);
        Track("two.mp3", "A", "B", disc: 0, track: 2);
        var changes = new List<LibraryChange>();
        Library.Changed += (_, change) => { lock (changes) changes.Add(change); };

        await Library.ScanAsync([_music], TestContext.Current.CancellationToken);

        lock (changes) Assert.Equal(2, changes.Sum(c => c.TracksAdded));
    }

    [Fact]
    public async Task Scanning_a_folder_again_does_not_add_its_tracks_twice()
    {
        Track("one.mp3", "A", "B", disc: 0, track: 1);
        await Library.ScanAsync([_music], TestContext.Current.CancellationToken);

        var again = await Library.ScanAsync([_music], TestContext.Current.CancellationToken);

        var list = await Library.ReadTrackListAsync(new TrackListQuery(ListFields), TestContext.Current.CancellationToken);
        Assert.Equal(1, list.Count);
        Assert.Equal(0, again.Added);
    }

    [Fact]
    public async Task An_unreadable_file_is_counted_and_not_added()
    {
        Junk("broken.mp3", 40 * 1024);

        var summary = await Library.ScanAsync([_music], TestContext.Current.CancellationToken);

        Assert.Equal(1, summary.Unreadable);
        Assert.Equal(0, summary.Added);
        Assert.Equal(0, (await Library.ReadTrackListAsync(new TrackListQuery(ListFields), TestContext.Current.CancellationToken)).Count);
    }

    private string Track(string name, string? artist, string album, uint disc, uint track) =>
        TaggedMedia.Mp3(_music, name, new TestTags(Title: name, Artist: artist, Album: album, DiscNo: disc, TrackNo: track));

    private string Junk(string name, int bytes)
    {
        var path = Path.Combine(_music, name);
        File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    private static IEnumerable<string> Paths(TrackList list) =>
        Enumerable.Range(0, list.Count).Select(row => list.Value(row, FieldCode.FilePath).Text!);
}
