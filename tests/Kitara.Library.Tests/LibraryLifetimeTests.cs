using Kitara.Audio.Tests;
using Kitara.Fields;
using Kitara.Tags;
using Kitara.Tags.Tests;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Library.Tests;

/// <summary>
/// The <b>Library</b> across opens and closes: what survives a restart, the folder it lays out on
/// first open, and the lock that keeps a second Kitara out.
/// </summary>
public sealed class LibraryLifetimeTests : IDisposable
{
    private readonly string _root = TestMedia.TempFolder();
    private readonly string _libraryFolder;
    private readonly string _music;
    private readonly List<SqliteLibrary> _opened = [];

    public LibraryLifetimeTests()
    {
        _libraryFolder = Path.Combine(_root, "library");
        _music = Directory.CreateDirectory(Path.Combine(_root, "music")).FullName;
    }

    public void Dispose()
    {
        foreach (var library in _opened) library.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task A_reopened_library_lists_the_same_tracks_with_the_same_values()
    {
        var fields = new[] { FieldCode.Title, FieldCode.Artist, FieldCode.Album, FieldCode.Year, FieldCode.FileDuration, FieldCode.FilePath, FieldCode.FileDateAdded };
        TaggedMedia.Flac(_music, "one.flac", new TestTags(Title: "One", Artist: "Singer", Album: "Record", Year: 1999));
        TaggedMedia.Mp3(_music, "two.mp3", new TestTags(Title: "Two", Artist: "Band", Album: "Other", Year: 2005));
        var first = Open();
        await first.ScanAsync([_music], TestContext.Current.CancellationToken);
        var before = Rows(await first.ReadTrackListAsync(new TrackListQuery(fields), TestContext.Current.CancellationToken), fields);
        first.Dispose();

        var reopened = Open();
        var after = Rows(await reopened.ReadTrackListAsync(new TrackListQuery(fields), TestContext.Current.CancellationToken), fields);

        Assert.Equal(2, after.Count);
        Assert.Equal(before, after);
        Assert.Equal(["Band", "Singer"], after.Select(row => ((FieldValue)row[2]).Text));
    }

    [Fact]
    public void The_first_open_creates_the_media_sub_folders()
    {
        Open();

        Assert.Equal(
            ["Audiobooks", "Exported Playlists", "Music", "Playlists", "Podcasts", "Video"],
            Directory.GetDirectories(_libraryFolder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_reopen_leaves_existing_sub_folders_and_their_files_alone()
    {
        Open().Dispose();
        var kept = Path.Combine(_libraryFolder, "Playlists", "mine.xautopf");
        File.WriteAllText(kept, "kept");
        Directory.Delete(Path.Combine(_libraryFolder, "Video"));

        Open();

        Assert.Equal("kept", File.ReadAllText(kept));
        Assert.True(Directory.Exists(Path.Combine(_libraryFolder, "Video")), "a missing sub-folder is created again");
    }

    [Fact]
    public void A_second_open_while_the_first_is_open_is_refused_as_in_use_and_succeeds_after_it_closes()
    {
        var first = Open();

        var refused = Assert.Throws<LibraryOpenException>(() => Open());
        Assert.Equal(LibraryOpenFailure.InUse, refused.Failure);
        Assert.Equal(_libraryFolder, refused.Folder);

        first.Dispose();
        var second = Open();
        Assert.Equal(_libraryFolder, second.Folder);
    }

    [Fact]
    public async Task A_refused_open_leaves_the_open_library_working()
    {
        var first = Open();
        Assert.Throws<LibraryOpenException>(() => Open());

        var list = await first.ReadTrackListAsync(new TrackListQuery([FieldCode.Title]), TestContext.Current.CancellationToken);

        Assert.Equal(0, list.Count);
    }

    [Fact]
    public void A_folder_that_cannot_be_created_is_refused_with_its_reason()
    {
        var file = Path.Combine(_root, "a-file");
        File.WriteAllText(file, "not a folder");

        var refused = Assert.Throws<LibraryOpenException>(() => SqliteLibrary.Open(Path.Combine(file, "library"), new TagReader(), NullLogger<SqliteLibrary>.Instance));

        Assert.Equal(LibraryOpenFailure.Unavailable, refused.Failure);
        Assert.NotNull(refused.InnerException);
        Assert.Contains(Path.Combine(file, "library"), refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unreadable_database_is_refused_with_its_reason_and_releases_the_lock()
    {
        Directory.CreateDirectory(_libraryFolder);
        File.WriteAllBytes(Path.Combine(_libraryFolder, "library.db"), Enumerable.Repeat((byte)0x5A, 8192).ToArray());

        var refused = Assert.Throws<LibraryOpenException>(() => Open());
        Assert.Equal(LibraryOpenFailure.Unavailable, refused.Failure);

        File.Delete(Path.Combine(_libraryFolder, "library.db"));
        Assert.Equal(_libraryFolder, Open().Folder);
    }

    private SqliteLibrary Open()
    {
        var library = SqliteLibrary.Open(_libraryFolder, new TagReader(), NullLogger<SqliteLibrary>.Instance);
        _opened.Add(library);
        return library;
    }

    /// <summary>Each row as its track id and field values, in list order.</summary>
    private static List<object[]> Rows(TrackList list, FieldCode[] fields) =>
        Enumerable.Range(0, list.Count)
            .Select(row => fields.Select(field => (object)list.Value(row, field)).Prepend(list.TrackAt(row)).ToArray())
            .ToList();
}
