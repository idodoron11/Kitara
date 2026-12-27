using Kitara.Fields;
using Microsoft.Data.Sqlite;

namespace Kitara.Library.Storage;

/// <summary>
/// Turns the rows of one read into <see cref="FieldValues"/>. Equal values of a <b>Field</b>, such as
/// the album of all its <b>Tracks</b>, become one object: the fields of a big list are then a fraction
/// of the work and the memory.
/// </summary>
/// <param name="fields">The fields, each once, whose columns follow the id, column 0.</param>
internal sealed class RowValues(FieldCode[] fields)
{
    private readonly FieldDataType[] types = [.. fields.Select(field => FieldRegistry.Get(field).DataType)];
    private readonly Dictionary<object, FieldValue[]>[] known = [.. fields.Select(_ => new Dictionary<object, FieldValue[]>())]; // by column value

    /// <summary>The values in the reader's current row.</summary>
    public FieldValues Of(SqliteDataReader reader)
    {
        var lists = new FieldValue[fields.Length][];
        for (var i = 0; i < lists.Length; i++)
        {
            var column = reader.GetValue(i + 1);
            if (!known[i].TryGetValue(column, out var list))
            {
                known[i][column] = list = [.. ListValues.Split(ColumnValues.FromColumn(types[i], column)).Where(value => !value.IsEmpty)];
            }

            lists[i] = list;
        }

        return FieldValues.FromLists(fields, lists);
    }
}
