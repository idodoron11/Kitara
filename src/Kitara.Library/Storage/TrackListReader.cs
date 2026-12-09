using System.Globalization;
using Kitara.Fields;
using Microsoft.Data.Sqlite;

namespace Kitara.Library.Storage;

/// <summary>
/// Reads a <see cref="TrackList"/> with a narrow column load: only the requested fields' columns and
/// the sort's, one pass. Each column becomes a value pool (distinct values decoded once, sorted by
/// <see cref="FieldValueComparer"/>, a rank per row); rows are sorted by comparing ranks.
/// </summary>
internal static class TrackListReader
{
    /// <summary>The default sort (Kitara's choice until milestone 07): Artist, Album, disc, track, path.</summary>
    private static readonly FieldCode[] DefaultSort =
        [FieldCode.Artist, FieldCode.Album, FieldCode.DiscNo, FieldCode.TrackNo, FieldCode.FilePath];

    public static TrackList Read(SqliteConnection connection, TrackListQuery query, Section section, CultureInfo culture, CancellationToken cancellationToken)
    {
        var columns = query.Fields.Concat(DefaultSort).Distinct().Select(FieldRegistry.Get).ToArray();
        foreach (var field in columns)
        {
            if (field.StorageClass == StorageClass.Derived || field.Code == FieldCode.None)
            {
                throw new NotSupportedException($"The track list cannot read {field.Name} yet: it has no column.");
            }
        }

        var ids = new List<long>();
        var raw = columns.Select(_ => new List<object?>()).ToArray();
        using (var command = connection.CreateCommand())
        {
            command.CommandText =
                $"SELECT id, {string.Join(", ", columns.Select(f => Schema.Column(f.Code)))} FROM track WHERE section = $section";
            command.Parameters.AddWithValue("$section", (int)section);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                ids.Add(reader.GetInt64(0));
                for (var c = 0; c < columns.Length; c++)
                {
                    raw[c].Add(reader.IsDBNull(c + 1) ? null : reader.GetValue(c + 1));
                }
            }
        }

        var unsortedPools = new Dictionary<FieldCode, Pool>();
        for (var c = 0; c < columns.Length; c++)
        {
            unsortedPools[columns[c].Code] = BuildPool(columns[c], raw[c], culture);
        }

        var order = SortedRows(ids.Count, DefaultSort.Select(code => unsortedPools[code].SortKeys).ToArray());
        var tracks = order.Select(row => new TrackId(ids[row])).ToArray();
        var pools = new Dictionary<FieldCode, ValuePool>();
        foreach (var code in query.Fields)
        {
            var pool = unsortedPools[code];
            pools[code] = new ValuePool(code, pool.Values, order.Select(row => pool.Ranks[row]).ToArray());
        }

        return new TrackList(tracks, [.. query.Fields], pools);
    }

    private static Pool BuildPool(FieldDefinition field, List<object?> column, CultureInfo culture)
    {
        // Distinct raw values first (null is its own entry), so each is decoded and compared once.
        var distinct = new Dictionary<object, int>();
        var hasEmpty = false;
        var firstPass = new int[column.Count];
        for (var row = 0; row < column.Count; row++)
        {
            var value = column[row];
            if (value is null)
            {
                hasEmpty = true;
                firstPass[row] = -1;
                continue;
            }

            if (!distinct.TryGetValue(value, out var index))
            {
                index = distinct.Count;
                distinct.Add(value, index);
            }

            firstPass[row] = index;
        }

        var decoded = new FieldValue[distinct.Count];
        foreach (var (value, index) in distinct)
        {
            decoded[index] = ColumnValues.FromColumn(field.DataType, value);
        }

        var byValue = Enumerable.Range(0, decoded.Length).ToArray();
        var comparer = FieldValueComparer.For(field.DataType, culture);
        Array.Sort(byValue, (x, y) => comparer.Compare(decoded[x], decoded[y]));

        var offset = hasEmpty ? 1 : 0;
        var values = new FieldValue[decoded.Length + offset];
        var rankOf = new int[decoded.Length];
        for (var rank = 0; rank < byValue.Length; rank++)
        {
            values[rank + offset] = decoded[byValue[rank]];
            rankOf[byValue[rank]] = rank + offset;
        }

        // Values that compare equal (the same text in another case) stay distinct for display but
        // sort as one: each gets the sort key of the first of them.
        var sortKeyOf = new int[values.Length];
        for (var rank = 1; rank < values.Length; rank++)
        {
            sortKeyOf[rank] = rank > offset && comparer.Compare(values[rank - 1], values[rank]) == 0 ? sortKeyOf[rank - 1] : rank;
        }

        var ranks = new int[column.Count];
        var sortKeys = new int[column.Count];
        for (var row = 0; row < column.Count; row++)
        {
            ranks[row] = firstPass[row] < 0 ? 0 : rankOf[firstPass[row]];
            sortKeys[row] = sortKeyOf[ranks[row]];
        }

        return new Pool(values, ranks, sortKeys);
    }

    private sealed record Pool(FieldValue[] Values, int[] Ranks, int[] SortKeys);

    private static int[] SortedRows(int count, int[][] sortRanks)
    {
        var rows = Enumerable.Range(0, count).ToArray();
        Array.Sort(rows, (x, y) =>
        {
            foreach (var ranks in sortRanks)
            {
                var byField = ranks[x].CompareTo(ranks[y]);
                if (byField != 0) return byField;
            }

            return x.CompareTo(y);
        });
        return rows;
    }
}
