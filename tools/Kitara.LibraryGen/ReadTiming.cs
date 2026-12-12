using System.Diagnostics;
using Kitara.Fields;
using Kitara.Library;
using Kitara.Tags;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.LibraryGen;

/// <summary>Times the track list's read (the factory Music columns) of an existing Library.</summary>
internal static class ReadTiming
{
    private static readonly FieldCode[] MusicColumns =
        [FieldCode.Artist, FieldCode.Title, FieldCode.Album, FieldCode.Year, FieldCode.Genre, FieldCode.Rating, FieldCode.FileDuration];

    public static async Task RunAsync(string folder, TextWriter output)
    {
        using var library = SqliteLibrary.Open(folder, new TagReader(), NullLogger<SqliteLibrary>.Instance);
        for (var run = 1; run <= 5; run++)
        {
            var allocated = GC.GetTotalAllocatedBytes(precise: true);
            var clock = Stopwatch.StartNew();
            var list = await library.ReadTrackListAsync(new TrackListQuery(MusicColumns));
            clock.Stop();
            var megabytes = (GC.GetTotalAllocatedBytes(precise: true) - allocated) / 1048576.0;
            var distinct = string.Join(", ", MusicColumns.Select(f => $"{f} {list.Pool(f).Values.Count:N0}"));
            await output.WriteLineAsync($"run {run}: {list.Count:N0} tracks in {clock.ElapsedMilliseconds} ms, {megabytes:N0} MB allocated; distinct: {distinct}");
        }

        SqliteConnection.ClearAllPools();
    }
}
