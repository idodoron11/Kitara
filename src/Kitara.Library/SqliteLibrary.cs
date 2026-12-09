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
    /// The media sub-folders a Library folder holds (LT-04): created on open when missing, never
    /// emptied or moved. Nothing is written into them in milestone 02.
    /// </summary>
    public static readonly IReadOnlyList<string> MediaFolderNames = ["Music", "Audiobooks", "Video", "Podcasts", "Playlists", "Exported Playlists"];

    private const int ScanBatchSize = 100;
    private const int StatusOk = 0;

    private readonly string connectionString;
    private readonly WriterThread writer;
    private readonly FileStream lockFile; // held open: the Library's lock (Storage/LibraryLock)
    private readonly ITagReader tags;
    private readonly ILogger<SqliteLibrary> logger;
    private readonly TimeProvider time;
    private readonly CultureInfo culture;
    private readonly object readGate = new(); // a monitor: Dispose waits on it for running reads
    private int activeReads;
    private bool disposed;

    private SqliteLibrary(string folder, string connectionString, SqliteConnection writeConnection, FileStream lockFile, ITagReader tags, ILogger<SqliteLibrary> logger, TimeProvider time)
    {
        Folder = folder;
        this.lockFile = lockFile;
        this.connectionString = connectionString;
        writer = new WriterThread(writeConnection);
        this.tags = tags;
        this.logger = logger;
        this.time = time;
        culture = CultureInfo.CurrentCulture;
    }

    /// <inheritdoc />
    public event EventHandler<LibraryChange>? Changed;

    /// <inheritdoc />
    public string Folder { get; }

    /// <summary>
    /// Opens the Library in <paramref name="folder"/>, creating the folder, its media sub-folders
    /// and its database (at the newest schema version) when absent, and takes the Library's lock
    /// until <see cref="Dispose"/>.
    /// </summary>
    /// <param name="time">The clock for date added; the system clock by default.</param>
    /// <exception cref="LibraryOpenException">
    /// <see cref="LibraryOpenFailure.InUse"/> when another process holds the lock;
    /// <see cref="LibraryOpenFailure.Unavailable"/> when the folder cannot be created or the
    /// database cannot be read.
    /// </exception>
    public static SqliteLibrary Open(string folder, ITagReader tags, ILogger<SqliteLibrary> logger, TimeProvider? time = null)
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
            return new SqliteLibrary(folder, connectionString, connection, lockFile, tags, logger, time ?? TimeProvider.System);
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
        return Task.Run(() => ScanAsyncCore(paths, cancellationToken), cancellationToken);
    }

    /// <inheritdoc />
    public Task<TrackList> ReadTrackListAsync(TrackListQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return ReadAsync(connection => TrackListReader.Read(connection, query, Section.Music, culture, cancellationToken), cancellationToken);
    }

    /// <inheritdoc />
    public Task<string?> FindPathAsync(TrackId track, CancellationToken cancellationToken = default) =>
        ReadAsync(
            connection =>
            {
                using var command = connection.CreateCommand();
                command.CommandText = $"SELECT {Schema.Column(FieldCode.FilePath)} FROM track WHERE id = $id";
                command.Parameters.AddWithValue("$id", track.Value);
                return command.ExecuteScalar() as string;
            },
            cancellationToken);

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
        var known = await writer.RunAsync(KnownPathKeys).ConfigureAwait(false);
        int added = 0, skipped = 0, unreadable = 0;
        var batch = new List<Dictionary<string, object>>(ScanBatchSize);
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!known.Add(PathKey.Of(file.FullName)))
            {
                skipped++;
                continue;
            }

            var result = tags.Read(file.FullName);
            if (result.Outcome == TagReadOutcome.Unreadable)
            {
                unreadable++;
                LogUnreadable(logger, file.FullName, result.Error);
                continue;
            }

            batch.Add(NewTrackRow(file, result));
            if (batch.Count == ScanBatchSize)
            {
                added += await WriteBatchAsync(batch).ConfigureAwait(false);
                batch = new List<Dictionary<string, object>>(ScanBatchSize);
            }
        }

        if (batch.Count > 0) added += await WriteBatchAsync(batch).ConfigureAwait(false);
        var summary = new ScanSummary(added, skipped, unreadable);
        LogScanned(logger, summary.Added, summary.Skipped, summary.Unreadable);
        return summary;
    }

    private static HashSet<string> KnownPathKeys(SqliteConnection connection)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT path_key FROM track";
        using var reader = command.ExecuteReader();
        while (reader.Read()) keys.Add(reader.GetString(0));
        return keys;
    }

    /// <summary>A new Track's columns: its File fields from the tags, its Prop fields from the file, date added, Music, OK.</summary>
    private Dictionary<string, object> NewTrackRow(FileInfo file, TagReadResult result)
    {
        var values = new FieldValues.Builder();
        foreach (var code in result.Fields.Codes)
        {
            if (FieldRegistry.Get(code).StorageClass == StorageClass.File) values.SetList(code, result.Fields.GetList(code));
        }

        values.Set(FieldCode.FilePath, FieldValue.FromString(file.FullName))
            .Set(FieldCode.FileName, FieldValue.FromString(file.Name))
            .Set(FieldCode.FileSize, FieldValue.FromNumber(file.Length))
            .Set(FieldCode.FileDateModified, FieldValue.FromDate(file.LastWriteTime, DatePrecision.Full))
            .Set(FieldCode.FileDateAdded, FieldValue.FromDate(time.GetLocalNow().DateTime, DatePrecision.Full));
        if (result.Properties is { } properties)
        {
            values.Set(FieldCode.FileDuration, FieldValue.FromTime(properties.Duration))
                .Set(FieldCode.FileSampleRate, Positive(properties.SampleRate))
                .Set(FieldCode.FileChannels, Positive(properties.Channels))
                .Set(FieldCode.FileBitrate, Positive(properties.Bitrate))
                .Set(FieldCode.BitDepth, Positive(properties.BitDepth));
        }

        var fields = values.Build();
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

        return row;
    }

    private static FieldValue Positive(int value) => value > 0 ? FieldValue.FromNumber(value) : FieldValue.Empty;

    /// <summary>Inserts the rows in one transaction on the writer thread and raises <see cref="Changed"/>.</summary>
    private Task<int> WriteBatchAsync(List<Dictionary<string, object>> rows) =>
        writer.RunAsync(connection =>
        {
            var inserted = 0;
            using (var transaction = connection.BeginTransaction())
            {
                foreach (var row in rows)
                {
                    using var command = connection.CreateCommand();
                    command.Transaction = transaction;
                    command.CommandText =
                        $"INSERT INTO track ({string.Join(", ", row.Keys)}) VALUES ({string.Join(", ", row.Keys.Select(k => "$" + k))}) " +
                        "ON CONFLICT (path_key, cue_track) DO NOTHING";
                    foreach (var (column, value) in row) command.Parameters.AddWithValue("$" + column, value);
                    inserted += command.ExecuteNonQuery();
                }

                transaction.Commit();
            }

            if (inserted > 0) Changed?.Invoke(this, new LibraryChange(inserted));
            return inserted;
        });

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

    [LoggerMessage(Level = LogLevel.Information, Message = "Scan finished: {Added} added, {Skipped} already in the library, {Unreadable} unreadable")]
    private static partial void LogScanned(ILogger logger, int added, int skipped, int unreadable);
}
