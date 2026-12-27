using System.Text;
using Kitara.Fields;

namespace Kitara.Library.Storage;

/// <summary>
/// The <c>library.db</c> schema (ADR 0002, SQLite access layer): ordered scripts, one per version,
/// with the version kept in <c>PRAGMA user_version</c>. Version 1 is generated from the field
/// registry: a wide <c>track</c> table with one column per stored <b>Field</b> (never Derived),
/// named <c>f</c> + <b>Field code</b>, and the <c>track_value</c> side table for
/// <b>Multi-value fields</b>. Version 2 adds the <b>Now Playing list</b> (ADR 0004).
/// </summary>
internal static class Schema
{
    // Declared before Scripts: static initialisers run in textual order and Version1 reads it.

    /// <summary>The stored fields, each with its column, in ascending <b>Field code</b> order.</summary>
    public static IReadOnlyList<FieldDefinition> StoredFields { get; } =
        [.. FieldRegistry.All.Where(f => f.Code != FieldCode.None && f.StorageClass != StorageClass.Derived)];

    /// <summary>The scripts, in order: script <c>i</c> upgrades version <c>i</c> to <c>i + 1</c>.</summary>
    public static IReadOnlyList<string> Scripts { get; } = [Version1(), Version2];

    /// <summary>The newest schema version, the one this build writes.</summary>
    public static int Version => Scripts.Count;

    /// <summary>The column of a stored field.</summary>
    public static string Column(FieldCode code) => "f" + (int)code;

    /// <summary>
    /// The <b>Now Playing list</b>: its <b>Entries</b> in the order of their positions, the places of the
    /// <b>Queued entries</b> in the order they play, those of the <b>Skip list</b>, and one row for where playback is. An Entry whose <b>Track</b> leaves the <b>Library</b> stays as a file; the index
    /// finds its rows then. The other index lists the few Tracks tagged to be kept in sequence, for shuffle.
    /// </summary>
    private static string Version2 =>
        """
        CREATE TABLE now_playing_entry (
          position INTEGER PRIMARY KEY,
          track INTEGER REFERENCES track (id) ON DELETE SET NULL,
          path TEXT NOT NULL,
          cue_track INTEGER
        );
        CREATE INDEX now_playing_entry_track ON now_playing_entry (track);
        CREATE TABLE now_playing_queued (
          position INTEGER PRIMARY KEY,
          entry INTEGER NOT NULL
        );
        CREATE TABLE now_playing_skipped (
          entry INTEGER PRIMARY KEY
        );
        CREATE TABLE now_playing_playback (
          id INTEGER PRIMARY KEY CHECK (id = 1),
          playing INTEGER,
          playing_path TEXT,
          elapsed INTEGER NOT NULL,
          state INTEGER NOT NULL,
          queued_since_start INTEGER NOT NULL,
          play_goes_on INTEGER NOT NULL
        );
        CREATE INDEX track_kept_in_sequence ON track (id) WHERE @keep = 1;
        """.Replace("@keep", Column(FieldCode.KeepTracksInSequence), StringComparison.Ordinal);

    private static string Version1()
    {
        var sql = new StringBuilder();
        sql.AppendLine("CREATE TABLE track (");
        sql.AppendLine("  id INTEGER PRIMARY KEY AUTOINCREMENT,");
        sql.AppendLine("  path_key TEXT NOT NULL,");
        sql.AppendLine("  cue_track INTEGER NOT NULL DEFAULT 0,");
        sql.AppendLine("  section INTEGER NOT NULL,");
        sql.AppendLine("  status INTEGER NOT NULL,");
        foreach (var field in StoredFields)
        {
            sql.Append("  ").Append(Column(field.Code)).Append(' ').Append(ColumnType(field.DataType)).AppendLine(",");
        }

        sql.AppendLine("  UNIQUE (path_key, cue_track)");
        sql.AppendLine(");");
        sql.AppendLine("CREATE TABLE track_value (");
        sql.AppendLine("  track INTEGER NOT NULL REFERENCES track (id) ON DELETE CASCADE,");
        sql.AppendLine("  field INTEGER NOT NULL,");
        sql.AppendLine("  position INTEGER NOT NULL,");
        sql.AppendLine("  value TEXT NOT NULL,");
        sql.AppendLine("  role INTEGER NOT NULL DEFAULT 0,");
        sql.AppendLine("  PRIMARY KEY (track, field, position)");
        sql.AppendLine(");");
        sql.AppendLine("CREATE INDEX track_value_field_value ON track_value (field, value);");
        return sql.ToString();
    }

    private static string ColumnType(FieldDataType type) => type switch
    {
        FieldDataType.Number => "REAL",
        FieldDataType.Rating or FieldDataType.Boolean or FieldDataType.Time => "INTEGER",
        _ => "TEXT", // String, Enum, Url, Date (ISO text, precision kept), None, Constant
    };
}
