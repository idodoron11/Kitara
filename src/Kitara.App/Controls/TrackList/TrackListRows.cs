using Kitara.Fields;
using Kitara.Library;
using LibraryTrackList = Kitara.Library.TrackList;

namespace Kitara.App.Controls.TrackList;

/// <summary>
/// What the track list draws: the <b>Library</b>'s ordered <b>Tracks</b> and the text of each cell.
/// Immutable, built off the UI thread and swapped in whole. Text is made once per distinct value of
/// each column's value pool, never per row: a cell is the text of its row's rank.
/// </summary>
public sealed class TrackListRows
{
    private readonly LibraryTrackList list;
    private readonly ValuePool?[] pools;
    private readonly string[][] texts;

    private TrackListRows(LibraryTrackList list, ValuePool?[] pools, string[][] texts)
    {
        this.list = list;
        this.pools = pools;
        this.texts = texts;
    }

    /// <summary>No rows.</summary>
    public static TrackListRows Empty { get; } = new(LibraryTrackList.Empty, [], []);

    /// <summary>The number of rows.</summary>
    public int Count => list.Count;

    /// <summary>
    /// The rows of <paramref name="list"/> for <paramref name="columns"/>, each distinct value turned
    /// into text by <paramref name="format"/>. The list must have been read with every column's field.
    /// </summary>
    public static TrackListRows Build(LibraryTrackList list, IReadOnlyList<TrackListColumn> columns, Func<FieldCode, FieldValue, string> format)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(format);
        var pools = new ValuePool?[columns.Count];
        var texts = new string[columns.Count][];
        for (var c = 0; c < columns.Count; c++)
        {
            if (columns[c].Field is not { } field)
            {
                texts[c] = [];
                continue;
            }

            var pool = list.Pool(field);
            pools[c] = pool;
            texts[c] = [.. pool.Values.Select(value => format(field, value))];
        }

        return new TrackListRows(list, pools, texts);
    }

    /// <summary>The <b>Tracks</b> of every row, in order.</summary>
    public IReadOnlyList<TrackId> Tracks => list.Tracks;

    /// <summary>The <b>Track</b> in <paramref name="row"/>.</summary>
    public TrackId TrackAt(int row) => list.TrackAt(row);

    /// <summary>Whether the <b>Track</b> in <paramref name="row"/> names an album; the list must have been read with that field.</summary>
    public bool HasAlbum(int row) => !list.Value(row, FieldCode.Album).IsEmpty;

    /// <summary>The text of the cell in <paramref name="row"/> and <paramref name="column"/>; "" for a column with no field.</summary>
    public string Text(int row, int column) =>
        pools[column] is { } pool ? texts[column][pool.RankAt(row)] : "";

    /// <summary>The value of the cell in <paramref name="row"/> and <paramref name="column"/> (a rating draws as stars); empty for a column with no field.</summary>
    public FieldValue Value(int row, int column) =>
        pools[column] is { } pool ? pool.ValueAt(row) : FieldValue.Empty;
}
