using System.Globalization;
using Kitara.Fields;
using Kitara.Library.Scanning;
using Kitara.Library.Storage;
using Kitara.Tags;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Kitara.Library;

/// <summary>
/// A <b>Library</b> in a folder, stored in its <c>library.db</c> (ADR 0002) through plain
/// Microsoft.Data.Sqlite: WAL mode, one writer thread, readers on their own connections.
/// </summary>
public sealed partial class SqliteLibrary : ILibrary
{
    /// <summary>The database file in the Library folder.</summary>
    public const string DatabaseFileName = "library.db";

    /// <summary>
    /// The media sub-folders a Library folder holds: created on open when missing, never
    /// emptied or moved. Nothing is written into them in milestone 02.
    /// </summary>
    public static readonly IReadOnlyList<string> MediaFolderNames = ["Music", "Audiobooks", "Video", "Podcasts", "Playlists", "Exported Playlists"];

    private const int ScanBatchSize = 100;
    private const int StatusOk = 0;

    /// <summary>How many Track ids one read names.</summary>
    private const int TrackReadChunk = 1_000;

    /// <summary>In how many parts at most the Tracks of one call are read at the same time; more gain nothing.</summary>
    private const int ReadParts = 4;

    private readonly string connectionString;
    private readonly WriterThread writer;
    private readonly FileStream lockFile; // held open: the Library's lock (Storage/LibraryLock)
    private readonly ITagReader tags;
    private readonly IAudioProbe? probe;
    private readonly ILogger<SqliteLibrary> logger;
    private readonly TimeProvider time;
    private readonly CultureInfo culture;
    private readonly object readGate = new(); // a monitor: Dispose waits on it for running reads
    private int activeReads;
    private bool disposed;

    private SqliteLibrary(string folder, string connectionString, SqliteConnection writeConnection, FileStream lockFile, ITagReader tags, IAudioProbe? probe, ILogger<SqliteLibrary> logger, TimeProvider time)
    {
        Folder = folder;
        this.lockFile = lockFile;
        this.connectionString = connectionString;
        writer = new WriterThread(writeConnection);
        this.tags = tags;
        this.probe = probe;
        this.logger = logger;
        this.time = time;
        culture = CultureInfo.CurrentCulture;
    }

    /// <inheritdoc />
    public event EventHandler<LibraryChange>? Changed;

    /// <inheritdoc />
    public event EventHandler<ScanProgress>? ScanProgressed;

    /// <inheritdoc />
    public string Folder { get; }

    /// <summary>
    /// Opens the Library in <paramref name="folder"/>, creating the folder, its media sub-folders
    /// and its database (at the newest schema version) when absent, and takes the Library's lock
    /// until <see cref="Dispose"/>.
    /// </summary>
    /// <param name="time">The clock for date added; the system clock by default.</param>
    /// <param name="probe">
    /// Reads the audio properties of files whose tags come with none; without it such files have
    /// no audio properties.
    /// </param>
    /// <exception cref="LibraryOpenException">
    /// <see cref="LibraryOpenFailure.InUse"/> when another process holds the lock;
    /// <see cref="LibraryOpenFailure.Unavailable"/> when the folder cannot be created or the
    /// database cannot be read.
    /// </exception>
    public static SqliteLibrary Open(string folder, ITagReader tags, ILogger<SqliteLibrary> logger, TimeProvider? time = null, IAudioProbe? probe = null)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(tags);
        ArgumentNullException.ThrowIfNull(logger);
        FileStream? lockFile = null;
        SqliteConnection? connection = null;
        try
        {
            Directory.CreateDirectory(folder);
            lockFile = LibraryLock.Acquire(folder);
            foreach (var name in MediaFolderNames) Directory.CreateDirectory(Path.Combine(folder, name));
            var connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(folder, DatabaseFileName),
                Mode = SqliteOpenMode.ReadWriteCreate,
            }.ToString();
            connection = new SqliteConnection(connectionString);
            connection.Open();
            Execute(connection, "PRAGMA journal_mode = WAL;");
            Execute(connection, "PRAGMA foreign_keys = ON;");
            Upgrade(connection);
            LogOpened(logger, folder);
            return new SqliteLibrary(folder, connectionString, connection, lockFile, tags, probe, logger, time ?? TimeProvider.System);
        }
        catch (Exception ex)
        {
            if (connection is not null)
            {
                connection.Dispose();
                SqliteConnection.ClearPool(connection);
            }

            lockFile?.Dispose();
            if (ex is LibraryOpenException) throw;
            throw new LibraryOpenException(LibraryOpenFailure.Unavailable, folder, $"The library in {folder} could not be opened: {ex.Message}", ex);
        }
    }

    /// <inheritdoc />
    public Task<ScanSummary> ScanAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return Task.Run(() => ScanAsyncCore(paths, cancellationToken), CancellationToken.None);
    }

    /// <inheritdoc />
    public Task<TrackList> ReadTrackListAsync(TrackListQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return ReadAsync(connection => TrackListReader.Read(connection, query, Section.Music, culture, cancellationToken), cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<TrackId, string>> FindPathsAsync(IReadOnlyList<TrackId> tracks, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        return ReadTracksAsync<string>(tracks, [FieldCode.FilePath], () => reader => reader.GetString(1), cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<KeyValuePair<TrackId, FieldValues>>> ReadAllFieldsAsync(IReadOnlyList<FieldCode> fields, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fields);
        FieldCode[] codes = [.. fields.Distinct()];
        var lastId = await ReadAsync(connection => Convert.ToInt64(Scalar(connection, "SELECT coalesce(max(id), 0) FROM track"), CultureInfo.InvariantCulture), cancellationToken).ConfigureAwait(false);
        var partSize = (lastId + ReadParts) / ReadParts; // of ids, from 0
        var parts = await Task.WhenAll(Enumerable.Range(0, ReadParts).Select(part => ReadAsync(
            connection =>
            {
                using var command = connection.CreateCommand();
                command.CommandText =
                    $"SELECT id, {Columns(codes)} FROM track " +
                    $"WHERE section = {(int)Section.Music} AND id >= $from AND id < $end ORDER BY id";
                command.Parameters.AddWithValue("$from", part * partSize);
                command.Parameters.AddWithValue("$end", (part + 1) * partSize);
                using var reader = command.ExecuteReader();
                var values = new RowValues(codes);
                var tracks = new List<KeyValuePair<TrackId, FieldValues>>();
                while (reader.Read()) tracks.Add(new(new TrackId(reader.GetInt64(0)), values.Of(reader)));
                return tracks;
            },
            cancellationToken))).ConfigureAwait(false);
        return [.. parts.SelectMany(part => part)];
    }

    /// <inheritdoc />
    public async Task<FieldValues> ReadFieldsAsync(TrackId track, IReadOnlyList<FieldCode> fields, CancellationToken cancellationToken = default) =>
        (await ReadFieldsAsync([track], fields, cancellationToken).ConfigureAwait(false)).GetValueOrDefault(track, FieldValues.Empty);

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<TrackId, FieldValues>> ReadFieldsAsync(IReadOnlyList<TrackId> tracks, IReadOnlyList<FieldCode> fields, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        ArgumentNullException.ThrowIfNull(fields);
        FieldCode[] codes = [.. fields.Distinct()];
        return ReadTracksAsync<FieldValues>(tracks, codes, () => new RowValues(codes).Of, cancellationToken);
    }

    /// <summary>
    /// Reads <paramref name="fields"/> (the columns after the id, column 0) of each of the <b>Tracks</b> the
    /// Library has. Many are read in parts at the same time, or the user would hear a big list start late.
    /// </summary>
    /// <param name="createRead">Makes what turns the current row into a value; one is made for each part.</param>
    private async Task<IReadOnlyDictionary<TrackId, T>> ReadTracksAsync<T>(
        IReadOnlyList<TrackId> tracks, IReadOnlyList<FieldCode> fields, Func<Func<SqliteDataReader, T>> createRead, CancellationToken cancellationToken)
    {
        var partSize = Math.Max(TrackReadChunk, (tracks.Count + ReadParts - 1) / ReadParts);
        var parts = await Task.WhenAll(tracks.OrderBy(track => track.Value).Chunk(partSize).Select(part => ReadAsync(
            connection =>
            {
                var read = createRead();
                var found = new List<KeyValuePair<TrackId, T>>(part.Length);
                foreach (var chunk in part.Chunk(TrackReadChunk))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    using var command = connection.CreateCommand();
                    command.CommandText =
                        $"SELECT id, {Columns(fields)} FROM track " +
                        $"WHERE id IN ({string.Join(",", chunk.Select(track => track.Value.ToString(CultureInfo.InvariantCulture)))})";
                    using var reader = command.ExecuteReader();
                    while (reader.Read()) found.Add(new(new TrackId(reader.GetInt64(0)), read(reader)));
                }

                return found;
            },
            cancellationToken))).ConfigureAwait(false);

        var all = new Dictionary<TrackId, T>(tracks.Count);
        foreach (var (track, value) in parts.SelectMany(part => part)) all[track] = value; // a Track asked for twice can be in two parts
        return all;
    }

    private static string Columns(IReadOnlyList<FieldCode> fields) => string.Join(", ", fields.Select(Schema.Column));

    /// <inheritdoc />
    public Task<IReadOnlyList<TrackId>> FindTracksKeptInSequenceAsync(CancellationToken cancellationToken = default) =>
        ReadAsync<IReadOnlyList<TrackId>>(
            connection =>
            {
                using var command = connection.CreateCommand();
                command.CommandText = $"SELECT id FROM track WHERE {Schema.Column(FieldCode.KeepTracksInSequence)} = 1";
                using var reader = command.ExecuteReader();
                var tracks = new List<TrackId>();
                while (reader.Read()) tracks.Add(new TrackId(reader.GetInt64(0)));
                return tracks;
            },
            cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<TrackId>> FindAlbumTracksAsync(TrackId track, CancellationToken cancellationToken = default)
    {
        var fields = await ReadFieldsAsync(track, Album.Fields, cancellationToken).ConfigureAwait(false);
        if (Album.Of(fields) is not { } album) return [];
        return await ReadAsync<IReadOnlyList<TrackId>>(
            connection =>
            {
                // The database picks the Tracks with the album's name; Album decides which are of the same album.
                connection.CreateCollation("ANY_CASE", (x, y) => string.Compare(x, y, StringComparison.OrdinalIgnoreCase));
                using var command = connection.CreateCommand();
                command.CommandText =
                    $"SELECT id, {Columns(Album.Fields)} FROM track WHERE {Schema.Column(FieldCode.Album)} = $name COLLATE ANY_CASE " +
                    $"ORDER BY {Schema.Column(FieldCode.DiscNo)}, {Schema.Column(FieldCode.TrackNo)}, {Schema.Column(FieldCode.FilePath)}";
                command.Parameters.AddWithValue("$name", fields[FieldCode.Album].Text);
                using var reader = command.ExecuteReader();
                var values = new RowValues([.. Album.Fields]);
                var tracks = new List<TrackId>();
                while (reader.Read())
                {
                    if (Album.Of(values.Of(reader)) == album) tracks.Add(new TrackId(reader.GetInt64(0)));
                }

                return tracks;
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<FieldValues> ReadFileFieldsAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        // On a thread of its own: a drive that hangs would keep one of the pool from everybody else.
        return Task.Factory.StartNew(
            () =>
            {
                try
                {
                    var result = ReadFile(path);
                    if (result.Outcome != TagReadOutcome.Unreadable) return FileFields(new FileInfo(path), result).Build();
                    LogFileUnreadable(logger, path, result.Error);
                }
                catch (Exception ex) when (ex is not (OutOfMemoryException or InsufficientExecutionStackException))
                {
                    LogFileUnreadableThrew(logger, ex, path); // as in a Scan: whatever reading one file throws
                }

                return FieldValues.Empty;
            },
            cancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    /// <inheritdoc />
    public Task<SavedNowPlaying> ReadNowPlayingAsync(CancellationToken cancellationToken = default) =>
        ReadAsync(connection => NowPlayingTables.Read(connection, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task SaveNowPlayingAsync(SavedNowPlaying nowPlaying)
    {
        ArgumentNullException.ThrowIfNull(nowPlaying);
        return writer.RunAsync(connection => NowPlayingTables.Write(connection, nowPlaying));
    }

    /// <inheritdoc />
    public Task SaveQueuedAsync(IReadOnlyList<int> queued, SavedPlayback playback)
    {
        ArgumentNullException.ThrowIfNull(queued);
        ArgumentNullException.ThrowIfNull(playback);
        return writer.RunAsync(connection => NowPlayingTables.WriteQueued(connection, queued, playback));
    }

    /// <inheritdoc />
    public Task SaveRemovedAsync(IReadOnlyList<int> removed, IReadOnlyList<int> queued, IReadOnlyList<int> skipped, SavedPlayback playback)
    {
        ArgumentNullException.ThrowIfNull(removed);
        ArgumentNullException.ThrowIfNull(queued);
        ArgumentNullException.ThrowIfNull(skipped);
        ArgumentNullException.ThrowIfNull(playback);
        return writer.RunAsync(connection => NowPlayingTables.Remove(connection, removed, queued, skipped, playback));
    }

    /// <inheritdoc />
    public Task SaveSkippedAsync(IReadOnlyList<int> skipped, SavedPlayback playback)
    {
        ArgumentNullException.ThrowIfNull(skipped);
        ArgumentNullException.ThrowIfNull(playback);
        return writer.RunAsync(connection => NowPlayingTables.WriteSkipped(connection, skipped, playback));
    }

    /// <inheritdoc />
    public Task SavePlaybackAsync(SavedPlayback playback)
    {
        ArgumentNullException.ThrowIfNull(playback);
        return writer.RunAsync(connection => NowPlayingTables.WritePlayback(connection, playback));
    }

    /// <summary>
    /// Finishes queued writes, waits for running reads, closes the database and releases the
    /// Library's lock. Calls made after
    /// it throw <see cref="ObjectDisposedException"/>.
    /// </summary>
    public void Dispose()
    {
        lock (readGate)
        {
            if (disposed) return;
            disposed = true;
            while (activeReads > 0) Monitor.Wait(readGate);
        }

        writer.Dispose();
        using (var pooled = new SqliteConnection(connectionString)) SqliteConnection.ClearPool(pooled);
        lockFile.Dispose(); // last: the database is closed before another Kitara may open it
    }

    /// <summary>Runs <paramref name="read"/> on a pool thread with its own reader connection (WAL: never blocked by the writer).</summary>
    private Task<T> ReadAsync<T>(Func<SqliteConnection, T> read, CancellationToken cancellationToken) =>
        Task.Run(
            () =>
            {
                lock (readGate)
                {
                    ObjectDisposedException.ThrowIf(disposed, this);
                    activeReads++;
                }

                try
                {
                    using var connection = new SqliteConnection(connectionString);
                    connection.Open();
                    return read(connection);
                }
                finally
                {
                    lock (readGate)
                    {
                        activeReads--;
                        Monitor.PulseAll(readGate);
                    }
                }
            },
            cancellationToken);

    private static void Upgrade(SqliteConnection connection)
    {
        var version = Convert.ToInt32(Scalar(connection, "PRAGMA user_version;"), CultureInfo.InvariantCulture);
        if (version > Schema.Version)
        {
            throw new InvalidOperationException(
                $"The library database is schema version {version}; this Kitara reads up to version {Schema.Version}.");
        }

        for (; version < Schema.Version; version++)
        {
            using var transaction = connection.BeginTransaction();
            Execute(connection, Schema.Scripts[version], transaction);
            Execute(connection, $"PRAGMA user_version = {version + 1};", transaction);
            transaction.Commit();
        }
    }

    private async Task<ScanSummary> ScanAsyncCore(IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        var files = ScanRules.Collect(paths);
        var known = await writer.RunAsync(KnownFiles).ConfigureAwait(false);
        int scanned = 0, added = 0, updated = 0, skipped = 0, unreadable = 0;
        var cancelled = false;
        var batch = new ScanBatch();
        ScanProgressed?.Invoke(this, new ScanProgress(0, files.Count, 0));
        foreach (var file in files)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                cancelled = true; // stop reading; what was read is still written below
                break;
            }

            var key = PathKey.Of(file.FullName);
            known.TryGetValue(key, out var existing);
            if (existing is not null && existing.Matches(file))
            {
                skipped++;
            }
            else
            {
                try
                {
                    var result = ReadFile(file.FullName);
                    if (result.Outcome == TagReadOutcome.Unreadable)
                    {
                        unreadable++;
                        LogUnreadable(logger, file.FullName, result.Error);
                    }
                    else if (existing is null)
                    {
                        batch.Added.Add(NewTrackRow(file, result));
                    }
                    else
                    {
                        batch.Updated.Add((existing.Id, UpdatedTrackRow(file, result)));
                    }
                }
                catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException or InsufficientExecutionStackException))
                {
                    // Whatever reading one file throws (tags, probe, file gone meanwhile), the Scan goes on.
                    unreadable++;
                    LogUnreadableThrew(logger, ex, file.FullName);
                }
            }

            if (batch.Count == ScanBatchSize)
            {
                (added, updated) = Sum((added, updated), await WriteBatchAsync(batch).ConfigureAwait(false));
                batch = new ScanBatch();
            }

            scanned++;
            ScanProgressed?.Invoke(this, new ScanProgress(scanned, files.Count, added));
        }

        if (batch.Count > 0) (added, updated) = Sum((added, updated), await WriteBatchAsync(batch).ConfigureAwait(false));
        ScanProgressed?.Invoke(this, new ScanProgress(scanned, files.Count, added));
        var summary = new ScanSummary(added, skipped, unreadable, updated, cancelled);
        LogScanned(logger, summary.Added, summary.Updated, summary.Skipped, summary.Unreadable, summary.Cancelled);
        return summary;
    }

    /// <summary>The file's tags, with the probe's audio properties when the tags reader gives none.</summary>
    private TagReadResult ReadFile(string path)
    {
        var result = tags.Read(path);
        if (result.Outcome != TagReadOutcome.Unreadable && result.Properties is null && probe?.Probe(path) is { } properties)
        {
            result = result with { Properties = properties };
        }

        return result;
    }

    private static (int Added, int Updated) Sum((int Added, int Updated) a, (int Added, int Updated) b) =>
        (a.Added + b.Added, a.Updated + b.Updated);

    /// <summary>Every Track's path key with what tells whether its file changed: size and modified time as stored.</summary>
    private static Dictionary<string, KnownFile> KnownFiles(SqliteConnection connection)
    {
        var known = new Dictionary<string, KnownFile>(StringComparer.Ordinal);
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT id, path_key, {Schema.Column(FieldCode.FileSize)}, {Schema.Column(FieldCode.FileDateModified)} FROM track";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            known[reader.GetString(1)] = new KnownFile(
                reader.GetInt64(0),
                reader.IsDBNull(2) ? null : reader.GetDouble(2),
                reader.IsDBNull(3) ? null : reader.GetString(3));
        }

        return known;
    }

    /// <summary>A new Track's columns: its File and Prop fields from the file, date added, Music, OK.</summary>
    private TrackRow NewTrackRow(FileInfo file, TagReadResult result)
    {
        var fields = TrackFields(file, result)
            .Set(FieldCode.FileDateAdded, FieldValue.FromDate(time.GetLocalNow().DateTime, DatePrecision.Full))
            .Build();
        var row = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["path_key"] = PathKey.Of(file.FullName),
            ["cue_track"] = 0L,
            ["section"] = (long)Section.Music,
            ["status"] = (long)StatusOk,
        };
        foreach (var code in fields.Codes)
        {
            row[Schema.Column(code)] = ColumnValues.ToColumn(FieldRegistry.Get(code), fields.GetList(code));
        }

        return new TrackRow(row, fields);
    }

    /// <summary>
    /// A changed file's columns: every File and Prop column, read afresh (null when the file no
    /// longer has the value). DB-class and Status columns are not in it, so they stay as they were.
    /// </summary>
    private static TrackRow UpdatedTrackRow(FileInfo file, TagReadResult result)
    {
        var fields = TrackFields(file, result).Build();
        var row = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var field in FieldRegistry.All)
        {
            if (field.Code != FieldCode.None && field.StorageClass is StorageClass.File or StorageClass.Prop)
            {
                row[Schema.Column(field.Code)] = ColumnValues.ToColumn(field, fields.GetList(field.Code));
            }
        }

        return new TrackRow(row, fields);
    }

    /// <summary>
    /// A <b>Track</b>'s File and Prop fields (<see cref="FileFields"/>). A file with no tag block at all
    /// (an untagged type such as <c>.mka</c>, or a file stripped of tags) takes its file name, without
    /// extension, as title.
    /// </summary>
    private static FieldValues.Builder TrackFields(FileInfo file, TagReadResult result)
    {
        var values = FileFields(file, result);
        if (result.Blocks == TagBlocks.None && result.Fields[FieldCode.Title].IsEmpty)
        {
            values.Set(FieldCode.Title, FieldValue.FromString(Path.GetFileNameWithoutExtension(file.Name)));
        }

        return values;
    }

    /// <summary>A file's File fields from its tags and its Prop fields from the file system and the audio properties.</summary>
    private static FieldValues.Builder FileFields(FileInfo file, TagReadResult result)
    {
        var values = new FieldValues.Builder();
        foreach (var code in result.Fields.Codes)
        {
            if (FieldRegistry.Get(code).StorageClass == StorageClass.File) values.SetList(code, result.Fields.GetList(code));
        }

        values.Set(FieldCode.FilePath, FieldValue.FromString(file.FullName))
            .Set(FieldCode.FileName, FieldValue.FromString(file.Name))
            .Set(FieldCode.FileSize, FieldValue.FromNumber(file.Length))
            .Set(FieldCode.FileDateModified, KnownFile.Modified(file));
        if (ScanRules.FileFormatOf(file.Name) is { } format)
        {
            values.Set(FieldCode.FileFormat, FieldValue.FromEnum(format));
        }

        if (result.Properties is { } properties)
        {
            values.Set(FieldCode.FileDuration, FieldValue.FromTime(properties.Duration))
                .Set(FieldCode.FileSampleRate, Positive(properties.SampleRate))
                .Set(FieldCode.FileChannels, Positive(properties.Channels))
                .Set(FieldCode.FileBitrate, Positive(properties.Bitrate))
                .Set(FieldCode.BitDepth, Positive(properties.BitDepth));
        }

        return values;
    }

    private static FieldValue Positive(int value) => value > 0 ? FieldValue.FromNumber(value) : FieldValue.Empty;

    /// <summary>
    /// Writes the batch in one transaction on the writer thread (inserts the new Tracks, updates the
    /// changed ones, each with its <c>track_value</c> rows) and raises <see cref="Changed"/>.
    /// </summary>
    private Task<(int Added, int Updated)> WriteBatchAsync(ScanBatch batch) =>
        writer.RunAsync(connection =>
        {
            int inserted = 0, updated = 0;
            using (var transaction = connection.BeginTransaction())
            using (var values = new TrackValueWriter(connection, transaction))
            {
                foreach (var (row, fields) in batch.Added)
                {
                    using var command = connection.CreateCommand();
                    command.Transaction = transaction;
                    command.CommandText =
                        $"INSERT INTO track ({string.Join(", ", row.Keys)}) VALUES ({string.Join(", ", row.Keys.Select(k => "$" + k))}) " +
                        "ON CONFLICT (path_key, cue_track) DO NOTHING RETURNING id";
                    foreach (var (column, value) in row) command.Parameters.AddWithValue("$" + column, value);
                    if (command.ExecuteScalar() is not long id) continue; // already in the Library
                    values.Rewrite(id, fields, isNewTrack: true);
                    inserted++;
                }

                foreach (var (id, (row, fields)) in batch.Updated)
                {
                    using var command = connection.CreateCommand();
                    command.Transaction = transaction;
                    command.CommandText = $"UPDATE track SET {string.Join(", ", row.Keys.Select(k => $"{k} = ${k}"))} WHERE id = $id";
                    foreach (var (column, value) in row) command.Parameters.AddWithValue("$" + column, value);
                    command.Parameters.AddWithValue("$id", id);
                    if (command.ExecuteNonQuery() == 0) continue;
                    values.Rewrite(id, fields, isNewTrack: false);
                    updated++;
                }

                transaction.Commit();
            }

            if (inserted > 0 || updated > 0) Changed?.Invoke(this, new LibraryChange(inserted, updated));
            return (inserted, updated);
        });

    /// <summary>A Track's <c>track</c> columns by name, and the field values they came from (for its <c>track_value</c> rows).</summary>
    private sealed record TrackRow(Dictionary<string, object> Columns, FieldValues Fields);

    /// <summary>The rows a Scan writes in one transaction.</summary>
    private sealed class ScanBatch
    {
        public List<TrackRow> Added { get; } = new(ScanBatchSize);

        public List<(long Id, TrackRow Row)> Updated { get; } = [];

        public int Count => Added.Count + Updated.Count;
    }

    /// <summary>A file the Library holds, with the size and modified time (as stored) a re-scan compares.</summary>
    private sealed record KnownFile(long Id, double? Size, string? ModifiedColumn)
    {
        private static readonly FieldDefinition ModifiedField = FieldRegistry.Get(FieldCode.FileDateModified);

        /// <summary>The file's modified time as the FileDateModified Field holds it (to the second).</summary>
        public static FieldValue Modified(FileInfo file) => FieldValue.FromDate(file.LastWriteTime, DatePrecision.Full);

        /// <summary>Whether the file on disk has the stored size and modified time.</summary>
        public bool Matches(FileInfo file) =>
            Size == file.Length &&
            string.Equals(ModifiedColumn, (string)ColumnValues.ToColumn(ModifiedField, [Modified(file)]), StringComparison.Ordinal);
    }

    private static void Execute(SqliteConnection connection, string sql, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static object? Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Library opened in {Folder}")]
    private static partial void LogOpened(ILogger logger, string folder);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Scan skipped {Path}: it could not be read ({Reason})")]
    private static partial void LogUnreadable(ILogger logger, string path, string? reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Scan skipped {Path}: reading it threw")]
    private static partial void LogUnreadableThrew(ILogger logger, Exception exception, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The tags of {Path} could not be read ({Reason})")]
    private static partial void LogFileUnreadable(ILogger logger, string path, string? reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reading the tags of {Path} threw")]
    private static partial void LogFileUnreadableThrew(ILogger logger, Exception exception, string path);

    [LoggerMessage(Level = LogLevel.Information, Message = "Scan finished: {Added} added, {Updated} re-read, {Skipped} unchanged, {Unreadable} unreadable (cancelled: {Cancelled})")]
    private static partial void LogScanned(ILogger logger, int added, int updated, int skipped, int unreadable, bool cancelled);
}
