using Kitara.Fields;

namespace Kitara.Library;

/// <summary>The permanent internal id of a <b>Track</b> in its <b>Library</b>; never reused.</summary>
public readonly record struct TrackId(long Value);

/// <summary>What changed in the <b>Library</b>: raised after each batch of writes is committed.</summary>
/// <param name="TracksAdded">How many <b>Tracks</b> the batch added.</param>
public sealed record LibraryChange(int TracksAdded);

/// <summary>What a <b>Scan</b> did.</summary>
/// <param name="Added">Files added as new <b>Tracks</b>.</param>
/// <param name="Skipped">Qualifying files already in the <b>Library</b>.</param>
/// <param name="Unreadable">Qualifying files that could not be read (logged, not added).</param>
public sealed record ScanSummary(int Added, int Skipped, int Unreadable);

/// <summary>What the track list asks the <b>Library</b> for.</summary>
/// <param name="Fields">The <b>Fields</b> the list shows; each comes back as a <see cref="ValuePool"/>.</param>
/// <remarks>
/// Milestone 02 lists every Music <b>Track</b> in the default sort: Artist, then Album, disc number,
/// track number and path. Milestone 07 adds the sort and grouping here.
/// </remarks>
public sealed record TrackListQuery(IReadOnlyList<FieldCode> Fields);

/// <summary>
/// One open <b>Library</b>: its database of <b>Tracks</b> and their <b>Fields</b>. The main seam
/// between the app and its music. Thread-safe. Writes go through one writer thread;
/// <see cref="Changed"/> is raised on it.
/// </summary>
public interface ILibrary : IDisposable
{
    /// <summary>The Library's folder, holding <c>library.db</c>.</summary>
    string Folder { get; }

    /// <summary>Raised on the Library's writer thread after <b>Tracks</b> are added.</summary>
    event EventHandler<LibraryChange>? Changed;

    /// <summary>
    /// <b>Scans</b> the folders (recursively) and files: every qualifying file not yet in the
    /// Library is read and added to the Music <b>Section</b>, linked in place. Runs off the
    /// caller's thread and writes in batches, raising <see cref="Changed"/> after each.
    /// </summary>
    Task<ScanSummary> ScanAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken = default);

    /// <summary>Reads the <b>Tracks</b> for the track list: ordered rows with their values held as value pools.</summary>
    Task<TrackList> ReadTrackListAsync(TrackListQuery query, CancellationToken cancellationToken = default);

    /// <summary>The file path of the <b>Track</b>, for playback; null when the Library has no such Track.</summary>
    Task<string?> FindPathAsync(TrackId track, CancellationToken cancellationToken = default);
}
