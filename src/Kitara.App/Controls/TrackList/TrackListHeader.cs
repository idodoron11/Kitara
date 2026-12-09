using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Kitara.App.Controls.TrackList;

/// <summary>The track list's column header row: the column titles over the list header colour.</summary>
internal sealed class TrackListHeader(TrackListView owner) : Control
{
    public override void Render(DrawingContext context)
    {
        var size = Bounds.Size;
        context.FillRectangle(owner.Brush(TrackListView.HeaderBackgroundKey), new Rect(size));
        owner.DrawCells(context, size, owner.Brush(TrackListView.HeaderForegroundKey), (column, _) => column.Header);
        context.FillRectangle(owner.Brush(TrackListView.HeaderBorderKey), new Rect(0, size.Height - 1, size.Width, 1));
    }
}
