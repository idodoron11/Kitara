using Kitara.Fields;
using Microsoft.Data.Sqlite;

namespace Kitara.Library.Storage;

/// <summary>
/// Writes the <c>track_value</c> side table (ADR 0002): one row per value of a <b>Multi-value
/// field</b> (track, field, position from 0, value, role 0), the copy that browsing and filtering
/// by a single value read. Used inside the transaction that writes the <c>track</c> row, so the
/// column and the side table always agree.
/// </summary>
internal sealed class TrackValueWriter : IDisposable
{
    /// <summary>The Multi-value fields a file read sets (File and Prop classes): a re-read replaces their rows.</summary>
    private static readonly string FileListFields = string.Join(
        ", ",
        Schema.StoredFields
            .Where(field => field.IsMultiValue && field.StorageClass is StorageClass.File or StorageClass.Prop)
            .Select(field => (int)field.Code));

    private readonly SqliteCommand delete;
    private readonly SqliteCommand insert;
    private readonly SqliteParameter deleteTrack;
    private readonly SqliteParameter insertTrack;
    private readonly SqliteParameter insertField;
    private readonly SqliteParameter insertPosition;
    private readonly SqliteParameter insertValue;

    public TrackValueWriter(SqliteConnection connection, SqliteTransaction transaction)
    {
        delete = connection.CreateCommand();
        delete.Transaction = transaction;
        delete.CommandText = $"DELETE FROM track_value WHERE track = $track AND field IN ({FileListFields})";
        deleteTrack = delete.Parameters.Add("$track", SqliteType.Integer);

        insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = "INSERT INTO track_value (track, field, position, value, role) VALUES ($track, $field, $position, $value, 0)";
        insertTrack = insert.Parameters.Add("$track", SqliteType.Integer);
        insertField = insert.Parameters.Add("$field", SqliteType.Integer);
        insertPosition = insert.Parameters.Add("$position", SqliteType.Integer);
        insertValue = insert.Parameters.Add("$value", SqliteType.Text);
    }

    /// <summary>
    /// Replaces the track's rows for every Multi-value field a file read sets with the values in
    /// <paramref name="fields"/> (a field with no value keeps no rows).
    /// </summary>
    public void Rewrite(long track, FieldValues fields, bool isNewTrack)
    {
        if (!isNewTrack)
        {
            deleteTrack.Value = track;
            delete.ExecuteNonQuery();
        }

        insertTrack.Value = track;
        foreach (var code in fields.Codes)
        {
            var field = FieldRegistry.Get(code);
            if (!field.IsMultiValue || field.StorageClass is not (StorageClass.File or StorageClass.Prop)) continue;
            var values = fields.GetList(code);
            insertField.Value = (long)code;
            for (var position = 0; position < values.Count; position++)
            {
                if (values[position].Text is not { } text) continue;
                insertPosition.Value = (long)position;
                insertValue.Value = text;
                insert.ExecuteNonQuery();
            }
        }
    }

    public void Dispose()
    {
        delete.Dispose();
        insert.Dispose();
    }
}
