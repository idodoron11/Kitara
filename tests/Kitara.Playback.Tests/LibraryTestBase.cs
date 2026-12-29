using Kitara.Audio.Tests;
using Kitara.Fields;
using Kitara.Library;
using Kitara.Tags;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Playback.Tests;

/// <summary>A real <b>Library</b> in a temporary folder, with a folder beside it for the music that a test adds.</summary>
public abstract class LibraryTestBase : IDisposable
{
    protected readonly string _folder = TestMedia.TempFolder();
    protected readonly string _music;
    protected readonly SqliteLibrary _library;

    /// <summary>The <b>Tracks</b> by title, and the other way round, as of the last <see cref="ScanAsync"/>.</summary>
    protected readonly Dictionary<string, TrackId> _tracks = [];
    protected readonly Dictionary<TrackId, string> _titles = [];

    protected LibraryTestBase()
    {
        _music = Directory.CreateDirectory(Path.Combine(_folder, "music")).FullName;
        _library = SqliteLibrary.Open(Path.Combine(_folder, "library"), new TagReader(), NullLogger<SqliteLibrary>.Instance);
    }

    public virtual void Dispose()
    {
        _library.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Scans the music folder and returns its Tracks in the track list's order.</summary>
    protected async Task<IReadOnlyList<TrackId>> ScanAsync()
    {
        await _library.ScanAsync([_music], TestContext.Current.CancellationToken);
        var list = await _library.ReadTrackListAsync(new TrackListQuery([FieldCode.Title]), TestContext.Current.CancellationToken);
        for (var row = 0; row < list.Count; row++)
        {
            if (list.Value(row, FieldCode.Title).Text is not { } title) continue;
            _tracks[title] = list.TrackAt(row);
            _titles[list.TrackAt(row)] = title;
        }

        return list.Tracks;
    }

    /// <summary>Runs <paramref name="sql"/> on the Library's database, for what Kitara cannot edit yet and for big Libraries.</summary>
    protected void Execute(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={Path.Combine(_folder, "library", SqliteLibrary.DatabaseFileName)};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        Assert.True(command.ExecuteNonQuery() > 0);
    }

    /// <summary>Sets a <b>Field</b> of the Tracks with these titles in the Library, as nothing in Kitara does yet; the Library does not say so.</summary>
    protected void SetField(FieldCode field, object? value, params IEnumerable<string> titles) =>
        Execute($"UPDATE track SET f{(int)field} = {value ?? "NULL"} WHERE id IN ({string.Join(",", titles.Select(title => _tracks[title].Value))})");

    protected string Mp3(string title) => Path.Combine(_music, title + ".mp3");
}
