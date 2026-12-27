using Kitara.Fields;

namespace Kitara.Library;

/// <summary>
/// The <b>Tracks</b> of a <see cref="TrackListQuery"/>, in order. Immutable, so it can be built off
/// the UI thread and swapped in. Values are not held per row: each <b>Field</b> has a
/// <see cref="ValuePool"/> of its distinct values in sort order and an integer rank per row.
/// </summary>
public sealed class TrackList
{
    private readonly TrackId[] tracks;
    private readonly Dictionary<FieldCode, ValuePool> pools;

    internal TrackList(TrackId[] tracks, IReadOnlyList<FieldCode> fields, Dictionary<FieldCode, ValuePool> pools)
    {
        this.tracks = tracks;
        Fields = fields;
        this.pools = pools;
    }

    /// <summary>A list with no rows and no fields.</summary>
    public static TrackList Empty { get; } = new([], [], []);

    /// <summary>The number of rows.</summary>
    public int Count => tracks.Length;

    /// <summary>The fields the list was read with.</summary>
    public IReadOnlyList<FieldCode> Fields { get; }

    /// <summary>The <b>Tracks</b> of every row, in order.</summary>
    public IReadOnlyList<TrackId> Tracks => tracks;

    /// <summary>The <b>Track</b> shown in <paramref name="row"/>.</summary>
    public TrackId TrackAt(int row) => tracks[row];

    /// <summary>The value pool of a field the list was read with.</summary>
    /// <exception cref="KeyNotFoundException">The list was not read with the field.</exception>
    public ValuePool Pool(FieldCode field) =>
        pools.TryGetValue(field, out var pool)
            ? pool
            : throw new KeyNotFoundException($"The track list was not read with the {field} field.");

    /// <summary>
    /// The value of <paramref name="field"/> in <paramref name="row"/>; a list is one text value
    /// (see <see cref="ListValues"/>, or read it with <see cref="Values"/>).
    /// </summary>
    public FieldValue Value(int row, FieldCode field) => Pool(field).ValueAt(row);

    /// <summary>The values of <paramref name="field"/> in <paramref name="row"/>: a list split apart, one value, or none.</summary>
    public IReadOnlyList<FieldValue> Values(int row, FieldCode field) => ListValues.Split(Value(row, field));
}

/// <summary>
/// One <b>Field</b>'s values in a <see cref="TrackList"/>: its distinct values in sort order
/// (<see cref="FieldValueComparer"/>, empty first) and each row's rank among them, so sorting
/// compares integers and a cell's text can be made once per distinct value.
/// </summary>
public sealed class ValuePool
{
    private readonly int[] ranks;

    internal ValuePool(FieldCode field, FieldValue[] values, int[] ranks)
    {
        Field = field;
        Values = values;
        this.ranks = ranks;
    }

    public FieldCode Field { get; }

    /// <summary>The distinct values, in sort order.</summary>
    public IReadOnlyList<FieldValue> Values { get; }

    /// <summary>The rank of <paramref name="row"/>'s value: its index in <see cref="Values"/>.</summary>
    public int RankAt(int row) => ranks[row];

    /// <summary>The value in <paramref name="row"/>.</summary>
    public FieldValue ValueAt(int row) => Values[ranks[row]];
}
