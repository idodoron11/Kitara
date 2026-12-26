using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Kitara.App.Controls.TrackList;

/// <summary>
/// The rows of a <see cref="RowsView"/>, in a moving strip so that a scroll redraws few rows. A pool of row
/// controls, one per visible row plus one, sits still inside one strip; a vertical scroll moves only
/// the strip, so a row control is re-arranged (and its drawing re-recorded) only when it takes a new
/// row, or when the strip re-bases every <see cref="StripRows"/> rows. Row <c>r</c> always uses pool
/// control <c>r % pool size</c>, so a row keeps its control while it stays in view.
/// </summary>
internal sealed class RowsBody : Control
{
    private const int StripRows = 256;

    private readonly RowsView owner;
    private readonly Strip strip = new();
    private readonly List<RowControl> pool = [];
    private Point? pressedAt; // where the left button is held on a row since

    public RowsBody(RowsView owner)
    {
        this.owner = owner;
        ClipToBounds = true;
        VisualChildren.Add(strip);
        LogicalChildren.Add(strip);
    }

    /// <summary>Redraws the row control showing <paramref name="row"/>, if one does.</summary>
    public void InvalidateRow(int row)
    {
        if (row >= 0 && pool.Count > 0 && pool[row % pool.Count] is { } control && control.Row == row) control.InvalidateVisual();
    }

    /// <summary>The rows the row controls show now.</summary>
    public IEnumerable<int> ShownRows() => pool.Where(control => control.Row >= 0).Select(control => control.Row);

    /// <summary>Redraws the row controls whose row matches <paramref name="changed"/>.</summary>
    public void InvalidateRows(Func<int, bool> changed)
    {
        foreach (var control in pool)
        {
            if (control.Row >= 0 && changed(control.Row)) control.InvalidateVisual();
        }
    }

    /// <summary>Redraws every row control (the rows or the columns changed).</summary>
    public void InvalidateRows()
    {
        foreach (var control in pool) control.InvalidateVisual();
        InvalidateArrange();
    }

    protected override Size MeasureOverride(Size availableSize) => default;

    protected override Size ArrangeOverride(Size finalSize)
    {
        var rowHeight = owner.RowHeight;
        var rowCount = owner.RowCount;
        var first = Math.Max(0, (int)(owner.VerticalOffset / rowHeight));
        var visible = (int)Math.Ceiling(finalSize.Height / rowHeight) + 1;
        while (pool.Count < visible) AddRowControl();

        var origin = first - (first % StripRows);
        strip.Arrange(new Rect(0, (origin * rowHeight) - owner.VerticalOffset, finalSize.Width, rowHeight));
        for (var i = 0; i < pool.Count; i++)
        {
            var row = first + i;
            var control = pool[row % pool.Count];
            var shown = i < visible && row < rowCount;
            var newRow = shown ? row : -1;
            if (control.Row != newRow || (shown && control.Bounds.Width != finalSize.Width)) control.InvalidateVisual();
            control.Row = newRow;
            control.IsVisible = shown;
            if (shown)
            {
                control.Measure(new Size(finalSize.Width, rowHeight));
                control.Arrange(new Rect(0, (row - origin) * rowHeight, finalSize.Width, rowHeight));
            }
        }

        if (first < rowCount) owner.OnRowsShown(first, Math.Min(visible, rowCount - first));
        return finalSize;
    }

    public override void Render(DrawingContext context) =>
        context.FillRectangle(owner.Brush(owner.EmptyBackgroundKey), new Rect(Bounds.Size));

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        var row = owner.RowAt(point.Position.Y);
        if (row < 0 || row >= owner.RowCount) return;
        if (point.Properties.PointerUpdateKind == PointerUpdateKind.RightButtonPressed) owner.OnRowRightPressed(row);
        if (!point.Properties.IsLeftButtonPressed) return;
        e.Handled = true;
        pressedAt = point.Position;
        owner.OnRowPressed(row, point.Position.X, e.ClickCount, e.KeyModifiers);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        owner.PointerAt(e.GetPosition(this).Y);
        if (pressedAt is { } from) owner.OnRowsDragged(from, e.GetPosition(this));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.InitialPressMouseButton == MouseButton.Left) Release(dropped: true);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        Release(dropped: false);
    }

    private void Release(bool dropped)
    {
        if (pressedAt is null) return;
        pressedAt = null;
        owner.OnRowReleased(dropped);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        owner.PointerAt(null);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        e.Handled = true;
        owner.ScrollBy(-e.Delta.Y * owner.RowHeight * 3);
    }

    private void AddRowControl()
    {
        var control = new RowControl(owner);
        pool.Add(control);
        strip.Add(control);
    }

    /// <summary>
    /// The still container the row controls sit in. It must not arrange its children itself: the
    /// default would put them back at (0, 0) on every pass and re-record them all.
    /// </summary>
    private sealed class Strip : Control
    {
        public void Add(Control child)
        {
            VisualChildren.Add(child);
            LogicalChildren.Add(child);
        }

        protected override Size ArrangeOverride(Size finalSize) => finalSize;
    }

    /// <summary>One pooled row control: it draws the row it shows. Not a per-row view model: it holds only the row index.</summary>
    private sealed class RowControl(RowsView owner) : Control
    {
        public int Row { get; set; } = -1;

        public override void Render(DrawingContext context)
        {
            if (Row >= 0) owner.Draw(context, Row, Bounds.Size);
        }
    }
}
