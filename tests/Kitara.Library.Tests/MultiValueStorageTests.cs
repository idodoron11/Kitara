using Kitara.Audio.Tests;
using Kitara.Fields;
using Kitara.Tags;
using Kitara.Tags.Tests;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Library.Tests;

/// <summary>
/// <b>Multi-value fields</b> in <c>library.db</c> (ADR 0002): the list joined with U+001F in the
/// field's column and one <c>track_value</c> row per value, both rewritten together. Checked through
/// SQLite from outside, as <see cref="DatabaseFormatTests"/> does, and through the track list.
/// </summary>
public sealed class MultiValueStorageTests : IDisposable
{
    private readonly string _root = TestMedia.TempFolder();
    private readonly string _libraryFolder;
    private readonly string _music;
    private SqliteLibrary? _library;

    public MultiValueStorageTests()
    {
        _libraryFolder = Path.Combine(_root, "library");
        _music = Directory.CreateDirectory(Path.Combine(_root, "music")).FullName;
    }

    private SqliteLibrary Library => _library ??= SqliteLibrary.Open(_libraryFolder, new TagReader(), NullLogger<SqliteLibrary>.Instance);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _library?.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task The_column_holds_the_list_joined_with_unit_separators_in_order()
    {
        Flac("song.flac", artists: ["Zed", "AC/DC", "Abba"], genres: ["Rock; Pop"]);

        await Library.ScanAsync([_music], Token);

        Assert.Equal("Zed\u001FAC/DC\u001FAbba", Column(FieldCode.Artist));
        Assert.Equal("Rock\u001FPop", Column(FieldCode.Genre));
        Assert.Equal("Title", Column(FieldCode.Title));
    }

    [Fact]
    public async Task The_side_table_holds_one_row_per_value_with_its_position()
    {
        Flac("song.flac", artists: ["Zed", "AC/DC", "Abba"], genres: ["Rock"]);

        await Library.ScanAsync([_music], Token);

        var id = TrackId();
        Assert.Equal(
            [
                (id, (long)FieldCode.Artist, 0L, "Zed", 0L),
                (id, (long)FieldCode.Artist, 1L, "AC/DC", 0L),
                (id, (long)FieldCode.Artist, 2L, "Abba", 0L),
                (id, (long)FieldCode.Genre, 0L, "Rock", 0L),
            ],
            SideTable());
    }

    [Fact]
    public async Task Fields_that_are_not_multi_value_get_no_side_table_rows()
    {
        Flac("song.flac", artists: [], genres: []);

        await Library.ScanAsync([_music], Token);

        Assert.Empty(SideTable());
    }

    [Fact]
    public async Task A_reread_that_changes_the_list_rewrites_the_column_and_the_side_table_with_no_stale_rows()
    {
        var path = Flac("song.flac", artists: ["One", "Two", "Three"], genres: ["Rock", "Pop"]);
        await Library.ScanAsync([_music], Token);
        var id = TrackId();

        TaggedMedia.Edit(path, file =>
        {
            var xiph = file.Tag<TagLib.Ogg.XiphComment>(TagLib.TagTypes.Xiph);
            xiph.SetField("ARTIST", "Two", "Four");
            xiph.RemoveField("GENRE");
        });
        File.SetLastWriteTime(path, File.GetLastWriteTime(path).AddMinutes(5));
        var summary = await Library.ScanAsync([_music], Token);

        Assert.Equal(1, summary.Updated);
        Assert.Equal("Two\u001FFour", Column(FieldCode.Artist));
        Assert.Null(Column(FieldCode.Genre));
        Assert.Equal(
            [
                (id, (long)FieldCode.Artist, 0L, "Two", 0L),
                (id, (long)FieldCode.Artist, 1L, "Four", 0L),
            ],
            SideTable());
    }

    [Fact]
    public async Task The_track_list_reads_the_whole_list()
    {
        Flac("song.flac", artists: ["AC/DC", "Second"], genres: []);

        await Library.ScanAsync([_music], Token);

        var list = await Library.ReadTrackListAsync(new TrackListQuery([FieldCode.Artist]), Token);
        Assert.Equal(["AC/DC", "Second"], list.Values(0, FieldCode.Artist).Select(value => value.Text!));
    }

    private string Flac(string name, string[] artists, string[] genres) =>
        TaggedMedia.Edit(TaggedMedia.Tone(_music, name), file =>
        {
            var xiph = file.Tag<TagLib.Ogg.XiphComment>(TagLib.TagTypes.Xiph);
            xiph.SetField("TITLE", "Title");
            if (artists.Length > 0) xiph.SetField("ARTIST", artists);
            if (genres.Length > 0) xiph.SetField("GENRE", genres);
        });

    private SqliteConnection Connect()
    {
        var connection = new SqliteConnection($"Data Source={Path.Combine(_libraryFolder, SqliteLibrary.DatabaseFileName)};Mode=ReadOnly;Pooling=False");
        connection.Open();
        return connection;
    }

    private long TrackId()
    {
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id FROM track";
        return (long)command.ExecuteScalar()!;
    }

    private string? Column(FieldCode code)
    {
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT f{(int)code} FROM track";
        return command.ExecuteScalar() as string;
    }

    private List<(long Track, long Field, long Position, string Value, long Role)> SideTable()
    {
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT track, field, position, value, role FROM track_value ORDER BY track, field, position";
        using var reader = command.ExecuteReader();
        var rows = new List<(long, long, long, string, long)>();
        while (reader.Read()) rows.Add((reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetString(3), reader.GetInt64(4)));
        return rows;
    }
}
