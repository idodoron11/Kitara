using System.Globalization;
using System.Text;
using Kitara.Fields;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Kitara.Library.Storage;

/// <summary>
/// Reads a <see cref="TrackList"/> with a narrow column load: only the requested fields' columns and
/// the sort's, in one pass. Each column becomes a value pool (distinct values decoded once, sorted by
/// <see cref="FieldValueComparer"/>, a rank per row), the pools built in parallel; rows are sorted
/// by comparing ranks, packed into one 64-bit key when they fit.
/// </summary>
/// <remarks>
/// This is the start-up read, so it steps SQLite's statement itself (the handle under
/// Microsoft.Data.Sqlite's connection) instead of going through a data reader: a value is taken as
/// its number or as its UTF-8 bytes, and text becomes a string only once per distinct value. At
/// 500,000 Tracks that is several times faster than reading each cell as a string.
/// Recorded exception, pending the owner's decision (milestone 02 review): the spec's SQLite access
/// is plain Microsoft.Data.Sqlite; this class alone steps SQLitePCL's raw API on its handle.
/// Every statement goes through <see cref="StepRows"/> and every cell through a <see cref="Column"/>.
/// </remarks>
internal static class TrackListReader
{
    /// <summary>
    /// The default sort (Kitara's choice until milestone 07): Artist, Album, disc, track, then
    /// <see cref="TieBreak"/>.
    /// </summary>
    private static readonly FieldCode[] DefaultSort = [FieldCode.Artist, FieldCode.Album, FieldCode.DiscNo, FieldCode.TrackNo];

    /// <summary>
    /// The default sort's last field. It only orders Tracks that tie on every other sort field, which
    /// is rare, so unless the list shows it, it is read for those Tracks only.
    /// </summary>
    private const FieldCode TieBreak = FieldCode.FilePath;

    /// <summary>How many Track ids one tie-break read names.</summary>
    private const int TieBreakChunk = 5_000;

    public static TrackList Read(SqliteConnection connection, TrackListQuery query, Section section, CultureInfo culture, CancellationToken cancellationToken)
    {
        var derived = query.Fields.Distinct().Select(FieldRegistry.Get).Where(f => f.StorageClass == StorageClass.Derived).ToArray();
        var fields = query.Fields
            .Concat(DefaultSort)
            .Concat(derived.SelectMany(f => DerivedFields.Inputs(f.Code)))
            .Distinct()
            .Select(FieldRegistry.Get)
            .Where(f => f.StorageClass != StorageClass.Derived)
            .ToArray();
        if (fields.Any(f => f.Code == FieldCode.None))
        {
            throw new NotSupportedException("The track list cannot read the None field: it has no column.");
        }

        var columns = fields.Select(Column.For).ToArray();
        var ids = ReadRows(connection, fields, columns, section, cancellationToken);

        var built = new Pool[columns.Length];
        Parallel.For(
            0,
            columns.Length,
            new ParallelOptions { CancellationToken = cancellationToken },
            c => built[c] = columns[c].BuildPool(culture));
        var byCode = new Dictionary<FieldCode, Pool>();
        for (var c = 0; c < fields.Length; c++) byCode[fields[c].Code] = built[c];

        var computed = new Pool[derived.Length];
        Parallel.For(
            0,
            derived.Length,
            new ParallelOptions { CancellationToken = cancellationToken },
            d => computed[d] = DerivedColumn.Compute(derived[d], ids.Count, byCode).BuildPool(culture));
        for (var d = 0; d < derived.Length; d++) byCode[derived[d].Code] = computed[d];

        var sort = DefaultSort.Select(code => byCode[code]).ToArray();
        var order = SortedRows(ids.Count, sort);
        var tieBreak = byCode.TryGetValue(TieBreak, out var shown)
            ? (Comparison<int>)((x, y) => shown.SortKeys[x].CompareTo(shown.SortKeys[y]))
            : null;
        BreakTies(order, sort, rows => tieBreak ?? ReadTieBreak(connection, ids, rows, culture, cancellationToken));

        var tracks = new TrackId[order.Length];
        for (var i = 0; i < order.Length; i++) tracks[i] = new TrackId(ids[order[i]]);
        var pools = new Dictionary<FieldCode, ValuePool>();
        foreach (var code in query.Fields.Distinct())
        {
            var pool = byCode[code];
            var ranks = new int[order.Length];
            for (var i = 0; i < order.Length; i++) ranks[i] = pool.Ranks[order[i]];
            pools[code] = new ValuePool(code, pool.Values, ranks);
        }

        return new TrackList(tracks, [.. query.Fields], pools);
    }

    /// <summary>
    /// Orders each run of rows that tie on every sort field by the tie-break comparison (then by
    /// read order). <paramref name="comparisonFor"/> is asked once, with every tied row, and only
    /// when there are ties.
    /// </summary>
    private static void BreakTies(int[] order, Pool[] sort, Func<List<int>, Comparison<int>> comparisonFor)
    {
        var runs = new List<(int Start, int Length)>();
        var tied = new List<int>();
        for (var start = 0; start < order.Length;)
        {
            var end = start + 1;
            while (end < order.Length && sort.All(pool => pool.SortKeys[order[end]] == pool.SortKeys[order[start]])) end++;
            if (end - start > 1)
            {
                runs.Add((start, end - start));
                for (var i = start; i < end; i++) tied.Add(order[i]);
            }

            start = end;
        }

        if (runs.Count == 0) return;
        var comparison = comparisonFor(tied);
        var comparer = Comparer<int>.Create((x, y) =>
        {
            var byTieBreak = comparison(x, y);
            return byTieBreak != 0 ? byTieBreak : x.CompareTo(y);
        });
        foreach (var (start, length) in runs) Array.Sort(order, start, length, comparer);
    }

    /// <summary>
    /// Reads the tie-break field of the given rows only (into a <see cref="Column"/>, decoded and
    /// ordered as any column is), and compares rows by its sort keys.
    /// </summary>
    private static Comparison<int> ReadTieBreak(SqliteConnection connection, List<long> ids, List<int> rows, CultureInfo culture, CancellationToken cancellationToken)
    {
        var rowOf = new Dictionary<long, int>(rows.Count);
        foreach (var row in rows) rowOf[ids[row]] = row;
        var column = Column.For(FieldRegistry.Get(TieBreak));
        var positionOf = new Dictionary<int, int>(rows.Count); // tied row -> its position in the column
        foreach (var chunk in rows.Chunk(TieBreakChunk))
        {
            var sql = $"SELECT id, {Schema.Column(TieBreak)} FROM track WHERE id IN ({string.Join(",", chunk.Select(row => ids[row].ToString(CultureInfo.InvariantCulture)))})";
            StepRows(connection, sql, cancellationToken, statement =>
            {
                positionOf[rowOf[raw.sqlite3_column_int64(statement, 0)]] = positionOf.Count;
                column.Add(statement, 1);
            });
        }

        var keys = column.BuildPool(culture).SortKeys;
        int KeyOf(int row) => positionOf.TryGetValue(row, out var position) ? keys[position] : -1;
        return (x, y) => KeyOf(x).CompareTo(KeyOf(y));
    }

    /// <summary>Steps the narrow select, handing each cell to its column; returns the Track ids in read order.</summary>
    private static List<long> ReadRows(SqliteConnection connection, FieldDefinition[] fields, Column[] columns, Section section, CancellationToken cancellationToken)
    {
        var sql = $"SELECT id, {string.Join(", ", fields.Select(f => Schema.Column(f.Code)))} FROM track WHERE section = {(int)section}";
        var ids = new List<long>();
        StepRows(connection, sql, cancellationToken, statement =>
        {
            ids.Add(raw.sqlite3_column_int64(statement, 0));
            for (var c = 0; c < columns.Length; c++) columns[c].Add(statement, c + 1);
        });
        return ids;
    }

    /// <summary>
    /// Prepares <paramref name="sql"/> on the connection's raw handle and hands each result row to
    /// <paramref name="onRow"/>, checking for cancellation every 4096 rows; throws on any SQLite error.
    /// </summary>
    private static void StepRows(SqliteConnection connection, string sql, CancellationToken cancellationToken, Action<sqlite3_stmt> onRow)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Check(connection, raw.sqlite3_prepare_v2(connection.Handle, sql, out var statement));
        using (statement)
        {
            int result;
            for (var row = 1; (result = raw.sqlite3_step(statement)) == raw.SQLITE_ROW; row++)
            {
                if ((row & 0xFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
                onRow(statement);
            }

            if (result != raw.SQLITE_DONE) Check(connection, result);
        }
    }

    private static void Check(SqliteConnection connection, int result)
    {
        if (result != raw.SQLITE_OK) SqliteException.ThrowExceptionForRC(result, connection.Handle);
    }

    /// <summary>
    /// The row order by the sort fields' sort keys, then the row read order. When every key's range
    /// fits, the keys are packed into one 64-bit number per row and sorted as numbers.
    /// </summary>
    private static int[] SortedRows(int count, Pool[] sort)
    {
        var rows = new int[count];
        for (var i = 0; i < count; i++) rows[i] = i;
        var bits = sort.Select(pool => BitsFor(pool.Values.Length)).ToArray();
        var rowBits = BitsFor(count);
        if (bits.Sum() + rowBits <= 63)
        {
            var keys = new long[count];
            for (var row = 0; row < count; row++)
            {
                long key = 0;
                for (var s = 0; s < sort.Length; s++) key = (key << bits[s]) | (uint)sort[s].SortKeys[row];
                keys[row] = (key << rowBits) | (uint)row;
            }

            Array.Sort(keys, rows);
            return rows;
        }

        Array.Sort(rows, (x, y) =>
        {
            foreach (var pool in sort)
            {
                var byField = pool.SortKeys[x].CompareTo(pool.SortKeys[y]);
                if (byField != 0) return byField;
            }

            return x.CompareTo(y);
        });
        return rows;
    }

    // Bits to hold 0 .. values - 1.
    private static int BitsFor(int values) => values <= 1 ? 0 : 32 - int.LeadingZeroCount(values - 1);

    /// <summary>
    /// A column's pool. <see cref="Ranks"/> index <see cref="Values"/> per row (read order);
    /// <see cref="SortKeys"/> are the ranks with values that compare equal (the same text in another
    /// case) sharing the key of the first of them, so they sort as one while staying distinct values.
    /// </summary>
    private sealed record Pool(FieldValue[] Values, int[] Ranks, int[] SortKeys);

    /// <summary>One column as read: its distinct raw values and, per row, the index of its value (-1 for none).</summary>
    private abstract class Column
    {
        private readonly List<int> rows = [];

        protected Column(FieldDefinition field) => Field = field;

        protected FieldDefinition Field { get; }

        public static Column For(FieldDefinition field) => field.DataType switch
        {
            FieldDataType.Number => new NumberColumn<double>(field, static (statement, ordinal) => raw.sqlite3_column_double(statement, ordinal)),
            FieldDataType.Rating or FieldDataType.Boolean or FieldDataType.Time =>
                new NumberColumn<long>(field, static (statement, ordinal) => raw.sqlite3_column_int64(statement, ordinal)),
            _ => new TextColumn(field),
        };

        public void Add(sqlite3_stmt statement, int ordinal) =>
            AddRow(raw.sqlite3_column_type(statement, ordinal) == raw.SQLITE_NULL ? -1 : IndexOf(statement, ordinal));

        /// <summary>Adds a row holding the value at <paramref name="index"/> (-1 for none).</summary>
        protected void AddRow(int index) => rows.Add(index);

        public Pool BuildPool(CultureInfo culture)
        {
            var decoded = Decode();
            var byValue = new int[decoded.Length];
            for (var i = 0; i < byValue.Length; i++) byValue[i] = i;
            var comparer = FieldValueComparer.For(Field.DataType, culture);
            Array.Sort(decoded.ToArray(), byValue, comparer);

            var hasEmpty = rows.Contains(-1);
            var offset = hasEmpty ? 1 : 0;
            var values = new FieldValue[decoded.Length + offset];
            var rankOf = new int[decoded.Length];
            for (var rank = 0; rank < byValue.Length; rank++)
            {
                values[rank + offset] = decoded[byValue[rank]];
                rankOf[byValue[rank]] = rank + offset;
            }

            var sortKeyOf = new int[values.Length];
            for (var rank = 1; rank < values.Length; rank++)
            {
                sortKeyOf[rank] = rank > offset && comparer.Compare(values[rank - 1], values[rank]) == 0 ? sortKeyOf[rank - 1] : rank;
            }

            var ranks = new int[rows.Count];
            var sortKeys = new int[rows.Count];
            for (var row = 0; row < rows.Count; row++)
            {
                var rank = rows[row] < 0 ? 0 : rankOf[rows[row]];
                ranks[row] = rank;
                sortKeys[row] = sortKeyOf[rank];
            }

            return new Pool(values, ranks, sortKeys);
        }

        /// <summary>The index of the cell's (non-null) value among the column's distinct values, adding it if new; -1 for no value.</summary>
        protected abstract int IndexOf(sqlite3_stmt statement, int ordinal);

        /// <summary>The distinct values as field values, by index.</summary>
        protected abstract FieldValue[] Decode();
    }

    private sealed class NumberColumn<T>(FieldDefinition field, Func<sqlite3_stmt, int, T> read) : Column(field)
        where T : struct
    {
        private readonly Dictionary<T, int> distinct = [];

        protected override int IndexOf(sqlite3_stmt statement, int ordinal)
        {
            var value = read(statement, ordinal);
            if (!distinct.TryGetValue(value, out var index))
            {
                index = distinct.Count;
                distinct.Add(value, index);
            }

            return index;
        }

        protected override FieldValue[] Decode()
        {
            var decoded = new FieldValue[distinct.Count];
            foreach (var (value, index) in distinct) decoded[index] = ColumnValues.FromColumn(Field.DataType, value);
            return decoded;
        }
    }

    /// <summary>A text column, its distinct values kept as UTF-8 bytes until decoded: a repeated value allocates nothing.</summary>
    private sealed class TextColumn(FieldDefinition field) : Column(field)
    {
        private readonly Dictionary<byte[], int> distinct = new(Utf8Comparer.Instance);

        protected override int IndexOf(sqlite3_stmt statement, int ordinal)
        {
            var bytes = raw.sqlite3_column_blob(statement, ordinal);
            if (bytes.IsEmpty) return -1; // "" is no value, as null is
            var lookup = distinct.GetAlternateLookup<ReadOnlySpan<byte>>();
            if (!lookup.TryGetValue(bytes, out var index))
            {
                index = distinct.Count;
                lookup.TryAdd(bytes, index);
            }

            return index;
        }

        protected override FieldValue[] Decode()
        {
            var decoded = new FieldValue[distinct.Count];
            foreach (var (bytes, index) in distinct) decoded[index] = ColumnValues.FromColumn(Field.DataType, Encoding.UTF8.GetString(bytes));
            return decoded;
        }
    }

    /// <summary>
    /// A <b>Derived field</b>'s column, computed from its input fields' pools: each distinct
    /// combination of input values is computed once (<see cref="DerivedFields"/>), and equal
    /// results share one value.
    /// </summary>
    private sealed class DerivedColumn : Column
    {
        private readonly List<FieldValue> distinct = [];

        private DerivedColumn(FieldDefinition field)
            : base(field)
        {
        }

        public static DerivedColumn Compute(FieldDefinition field, int rowCount, Dictionary<FieldCode, Pool> pools)
        {
            var column = new DerivedColumn(field);
            var inputs = DerivedFields.Inputs(field.Code).Select(FieldRegistry.Get).ToArray();
            if (inputs.Length == 0)
            {
                for (var row = 0; row < rowCount; row++) column.AddRow(-1);
                return column;
            }

            // A dense id per distinct combination of input ranks, built one input at a time.
            var combination = (int[])pools[inputs[0].Code].Ranks.Clone();
            var combinations = pools[inputs[0].Code].Values.Length;
            foreach (var input in inputs.Skip(1))
            {
                var ranks = pools[input.Code].Ranks;
                var ids = new Dictionary<long, int>();
                for (var row = 0; row < rowCount; row++)
                {
                    var key = ((long)combination[row] << 32) | (uint)ranks[row];
                    if (!ids.TryGetValue(key, out var id))
                    {
                        id = ids.Count;
                        ids.Add(key, id);
                    }

                    combination[row] = id;
                }

                combinations = ids.Count;
            }

            var indexOf = new int[combinations];
            Array.Fill(indexOf, int.MinValue);
            var valueIndex = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var row = 0; row < rowCount; row++)
            {
                ref var index = ref indexOf[combination[row]];
                if (index == int.MinValue) index = column.IndexOfResult(field, inputs, pools, row, valueIndex);
                column.AddRow(index);
            }

            return column;
        }

        protected override int IndexOf(sqlite3_stmt statement, int ordinal) =>
            throw new NotSupportedException("A Derived field has no column to read.");

        protected override FieldValue[] Decode() => [.. distinct];

        /// <summary>Computes the field for <paramref name="row"/>'s input values; the index of the result, -1 when empty.</summary>
        private int IndexOfResult(FieldDefinition field, FieldDefinition[] inputs, Dictionary<FieldCode, Pool> pools, int row, Dictionary<string, int> valueIndex)
        {
            var track = new FieldValues.Builder();
            foreach (var input in inputs)
            {
                var pool = pools[input.Code];
                var value = pool.Values[pool.Ranks[row]];
                if (input.IsMultiValue)
                {
                    track.SetList(input.Code, ListValues.Split(value));
                }
                else
                {
                    track.Set(input.Code, value);
                }
            }

            var result = DerivedFields.Compute(field.Code, track.Build());
            if (result.Count == 0) return -1;
            var joined = ListValues.Join(result);
            var key = Key(joined);
            if (!valueIndex.TryGetValue(key, out var index))
            {
                index = distinct.Count;
                distinct.Add(joined);
                valueIndex.Add(key, index);
            }

            return index;
        }

        /// <summary>A text that tells the values a Derived field computes apart (text, number or flag).</summary>
        private static string Key(FieldValue value) =>
            value.Text is { } text ? "t" + text
            : value.Number is { } number ? "n" + number.ToString("R", CultureInfo.InvariantCulture)
            : value.Boolean is { } flag ? (flag ? "b1" : "b0")
            : throw new NotSupportedException("A Derived field computes text, a number or a flag.");
    }

    /// <summary>Compares UTF-8 byte strings by content, also against a span, so a lookup needs no array.</summary>
    private sealed class Utf8Comparer : IEqualityComparer<byte[]>, IAlternateEqualityComparer<ReadOnlySpan<byte>, byte[]>
    {
        public static Utf8Comparer Instance { get; } = new();

        public bool Equals(byte[]? x, byte[]? y) => x.AsSpan().SequenceEqual(y);

        public int GetHashCode(byte[] obj) => GetHashCode((ReadOnlySpan<byte>)obj);

        public bool Equals(ReadOnlySpan<byte> alternate, byte[] other) => alternate.SequenceEqual(other);

        public int GetHashCode(ReadOnlySpan<byte> alternate)
        {
            var hash = default(HashCode);
            hash.AddBytes(alternate);
            return hash.ToHashCode();
        }

        public byte[] Create(ReadOnlySpan<byte> alternate) => alternate.ToArray();
    }
}
