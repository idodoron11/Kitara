using System.Collections;
using Kitara.Library;

namespace Kitara.App.Controls.TrackList;

/// <summary>
/// The selected <b>Tracks</b> in view order, as they were when it was taken. Taking it only looks for
/// the first of them, so the UI thread never builds a long list: selecting everything is the view's
/// own list, and any other selection is listed when it is first counted or read, on the thread that
/// does so. Can be read on any thread.
/// </summary>
public sealed class SelectedTracks : IReadOnlyList<TrackId>
{
    private readonly TrackListRows rows;
    private readonly Lazy<IReadOnlyList<TrackId>> tracks;

    internal SelectedTracks(TrackListRows rows, TrackSelection selection)
    {
        this.rows = rows;
        var taken = selection.Copy();
        IsAll = taken.IsAll;
        tracks = new Lazy<IReadOnlyList<TrackId>>(() => IsAll ? rows.Tracks : [.. rows.Tracks.Where(taken.Contains)]);
        FirstRow = -1;
        for (var row = 0; row < rows.Count && FirstRow < 0 && !taken.IsEmpty; row++)
        {
            if (taken.Contains(rows.TrackAt(row))) FirstRow = row;
        }
    }

    /// <summary>No Tracks.</summary>
    public static SelectedTracks None { get; } = new(TrackListRows.Empty, new TrackSelection());

    /// <summary>Whether it holds every row of the view.</summary>
    public bool IsAll { get; }

    /// <summary>The row of the first selected Track; -1 when none is selected.</summary>
    public int FirstRow { get; }

    /// <summary>The first selected Track; null when none is selected.</summary>
    public TrackId? First => FirstRow < 0 ? null : rows.TrackAt(FirstRow);

    /// <summary>Whether the first selected Track names an album.</summary>
    public bool IsFirstOnAlbum => FirstRow >= 0 && rows.HasAlbum(FirstRow);

    public int Count => tracks.Value.Count;

    public TrackId this[int index] => tracks.Value[index];

    public IEnumerator<TrackId> GetEnumerator() => tracks.Value.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
