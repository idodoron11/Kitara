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

    protected string Mp3(string title) => Path.Combine(_music, title + ".mp3");
}
