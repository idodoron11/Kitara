using Kitara.Fields;

namespace Kitara.Library;

/// <summary>The permanent internal id of a <b>Track</b> in its <b>Library</b>; never reused.</summary>
public readonly record struct TrackId(long Value);

/// <summary>What changed in the <b>Library</b>: raised after each batch of writes is committed.</summary>
/// <param name="TracksAdded">How many <b>Tracks</b> the batch added.</param>
/// <param name="TracksUpdated">How many existing <b>Tracks</b> the batch re-read from their changed files.</param>
public sealed record LibraryChange(int TracksAdded, int TracksUpdated = 0);

/// <summary>What a <b>Scan</b> did.</summary>
/// <param name="Added">Files added as new <b>Tracks</b>.</param>
/// <param name="Skipped">Qualifying files already in the <b>Library</b> and unchanged (not read).</param>
/// <param name="Unreadable">Qualifying files that could not be read (logged, not added).</param>
/// <param name="Updated">Files already in the Library whose size or modified time changed: re-read, their File and Prop <b>Fields</b> updated.</param>
/// <param name="Cancelled">Whether the Scan was cancelled; the counts say what it did before it stopped.</param>
public sealed record ScanSummary(int Added, int Skipped, int Unreadable, int Updated = 0, bool Cancelled = false);

/// <summary>How far a running <b>Scan</b> is.</summary>
/// <param name="Scanned">Qualifying files dealt with so far (added, skipped, updated or unreadable).</param>
/// <param name="Total">Qualifying files the Scan found.</param>
/// <param name="Added">New <b>Tracks</b> written so far.</param>
public sealed record ScanProgress(int Scanned, int Total, int Added);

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
    /// Raised on the scanning thread as a <b>Scan</b> runs: once with 0 scanned when it has found
    /// its files, after each file, and once more when its last batch is written.
    /// </summary>
    event EventHandler<ScanProgress>? ScanProgressed;

    /// <summary>
    /// <b>Scans</b> the folders (recursively) and files: every qualifying file not yet in the
    /// Library is read and added to the Music <b>Section</b>, linked in place; a file already in it
    /// is re-read only when its size or modified time changed, and then only its File and Prop
    /// <b>Fields</b> are updated. Runs off the caller's thread and writes in batches, raising
    /// <see cref="Changed"/> after each. Cancelling stops reading files, writes what was read and
    /// returns a summary marked <see cref="ScanSummary.Cancelled"/> (it does not throw).
    /// </summary>
    Task<ScanSummary> ScanAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken = default);

    /// <summary>Reads the <b>Tracks</b> for the track list: ordered rows with their values held as value pools.</summary>
    Task<TrackList> ReadTrackListAsync(TrackListQuery query, CancellationToken cancellationToken = default);

    /// <summary>The file path of each of the <b>Tracks</b>, for playback; a Track the Library does not have is left out.</summary>
    Task<IReadOnlyDictionary<TrackId, string>> FindPathsAsync(IReadOnlyList<TrackId> tracks, CancellationToken cancellationToken = default);

    /// <summary>The given stored <b>Fields</b> (not Derived ones) of every Music <b>Track</b>, in the order they were added.</summary>
    Task<IReadOnlyList<KeyValuePair<TrackId, FieldValues>>> ReadAllFieldsAsync(IReadOnlyList<FieldCode> fields, CancellationToken cancellationToken = default);

    /// <summary>
    /// The given stored <b>Fields</b> (not Derived ones) of one <b>Track</b>; no values when the
    /// Library has no such Track.
    /// </summary>
    Task<FieldValues> ReadFieldsAsync(TrackId track, IReadOnlyList<FieldCode> fields, CancellationToken cancellationToken = default);

    /// <summary>As the other overload, for many <b>Tracks</b> in one read; a Track the Library does not have is left out.</summary>
    Task<IReadOnlyDictionary<TrackId, FieldValues>> ReadFieldsAsync(IReadOnlyList<TrackId> tracks, IReadOnlyList<FieldCode> fields, CancellationToken cancellationToken = default);

    /// <summary>The <b>Tracks</b> tagged to be kept in sequence when shuffled, in no order.</summary>
    Task<IReadOnlyList<TrackId>> FindTracksKeptInSequenceAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// The <b>Tracks</b> of the album <paramref name="track"/> is on (<see cref="Album"/>), itself
    /// included, by disc and track number; none when it names no album or the Library does not have it.
    /// </summary>
    Task<IReadOnlyList<TrackId>> FindAlbumTracksAsync(TrackId track, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads the File and Prop <b>Fields</b> of a file as a <b>Scan</b> would, without adding it to the
    /// Library; a file without a title has none. No values when the file cannot be read.
    /// </summary>
    Task<FieldValues> ReadFileFieldsAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>The <b>Now Playing list</b> last saved in this Library; empty in a new one.</summary>
    Task<SavedNowPlaying> ReadNowPlayingAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves the <b>Now Playing list</b> with where playback is in it, replacing the saved one. Runs on
    /// the Library's writer thread. An <b>Entry</b> whose <b>Track</b> the Library does not have is kept as a file.
    /// </summary>
    /// <param name="nowPlaying">Read later on another thread: do not change it after the call.</param>
    Task SaveNowPlayingAsync(SavedNowPlaying nowPlaying);

    /// <summary>
    /// Saves only the <b>Queued entries</b> of the saved <b>Now Playing list</b> and where playback is in
    /// it. Runs on the Library's writer thread.
    /// </summary>
    /// <param name="queued">As <see cref="SavedNowPlaying.Queued"/>. Read later on another thread: do not change it after the call.</param>
    Task SaveQueuedAsync(IReadOnlyList<int> queued, SavedPlayback playback);

    /// <summary>
    /// Removes <b>Entries</b> from the saved <b>Now Playing list</b>, without writing those that stay, and
    /// saves the <b>Queued entries</b>, the <b>Skip list</b> and where playback is in what is left. Runs on the Library's writer thread.
    /// </summary>
    /// <param name="removed">Their places in the saved list, ascending. Read later on another thread: do not change it after the call.</param>
    /// <param name="queued">As for <see cref="SaveQueuedAsync"/>, by the places after the removal.</param>
    /// <param name="skipped">As for <see cref="SaveSkippedAsync"/>, by the places after the removal.</param>
    Task SaveRemovedAsync(IReadOnlyList<int> removed, IReadOnlyList<int> queued, IReadOnlyList<int> skipped, SavedPlayback playback);

    /// <summary>As <see cref="SaveQueuedAsync"/>, for the <b>Skip list</b>.</summary>
    /// <param name="skipped">As <see cref="SavedNowPlaying.Skipped"/>. Read later on another thread: do not change it after the call.</param>
    Task SaveSkippedAsync(IReadOnlyList<int> skipped, SavedPlayback playback);

    /// <summary>Saves only where playback is in the saved <b>Now Playing list</b>. Runs on the Library's writer thread.</summary>
    Task SavePlaybackAsync(SavedPlayback playback);
}
