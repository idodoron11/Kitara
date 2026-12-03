// PROTOTYPE: custom grouped track list (the fallback named by the Avalonia research): a ListBox with a
// VirtualizingStackPanel whose rows are drawn in Render(), plus a header that resizes columns.
// Group headers are ordinary rows that draw across the full width, which the TreeDataGrid fork cannot do.
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace KitaraProto;

public sealed class TrackColumn
{
    public required string Header { get; init; }
    public required Func<Track, string> Get { get; init; }
    public double Width { get; set; }
    public bool Right { get; init; }
}

public sealed class ColumnSet
{
    public List<TrackColumn> Columns { get; } = new();
    public event Action? Changed;
    public void RaiseChanged() => Changed?.Invoke();
    public const double Indent = 16;   // room for the playing-track marker
}

static class Draw
{
    public static readonly Typeface Face = new(FontFamily.Default);
    public static readonly Typeface Bold = new(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold);

    public static IBrush Res(StyledElement e, string key) =>
        e.TryFindResource(key, e.ActualThemeVariant, out var v) && v is IBrush b ? b : Brushes.Magenta;

    public static void Text(DrawingContext ctx, string s, Typeface face, double size, IBrush fg, double x, double width, double height, bool right = false)
    {
        if (width < 8 || string.IsNullOrEmpty(s)) return;
        var ft = new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, size, fg)
        {
            MaxTextWidth = width, Trimming = TextTrimming.CharacterEllipsis, MaxLineCount = 1,
        };
        double dx = right ? Math.Max(0, width - ft.WidthIncludingTrailingWhitespace) : 0;
        ctx.DrawText(ft, new Point(x + dx, (height - ft.Height) / 2));
    }
}

/// <summary>One drawn row: a group header (full width) or a track (one cell per column).</summary>
public sealed class TrackRowView : Control
{
    readonly ColumnSet _cols;
    public TrackRowView(ColumnSet cols) { _cols = cols; Height = 26; }

    IDisposable? _selSub;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _cols.Changed += InvalidateVisual;
        // Redraw exactly when this row's own item changes selection (the list's SelectionChanged can fire before the container updates).
        _selSub = this.FindAncestorOfType<ListBoxItem>()?.GetObservable(ListBoxItem.IsSelectedProperty).Subscribe(new Obs(this));
    }
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _cols.Changed -= InvalidateVisual;
        _selSub?.Dispose(); _selSub = null;
    }

    sealed class Obs(Control c) : IObserver<bool>
    {
        public void OnNext(bool v) => c.InvalidateVisual();
        public void OnError(Exception e) { }
        public void OnCompleted() { }
    }
    protected override void OnDataContextChanged(EventArgs e) { base.OnDataContextChanged(e); InvalidateVisual(); }

    public override void Render(DrawingContext ctx)
    {
        // Transparent fill over the whole row: Avalonia hit-tests what was drawn, so undrawn areas (odd rows) would not take clicks.
        ctx.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (DataContext is not TrackRow row) return;
        var item = this.FindAncestorOfType<ListBoxItem>();
        bool selected = item?.IsSelected == true;
        var fg = Draw.Res(this, selected ? "K.HighlightFg" : "K.ContentFg");
        if (row.IsHeader)
        {
            ctx.FillRectangle(Draw.Res(this, "K.ContentBg"), new Rect(Bounds.Size));
            var ft = new FormattedText(row.Header!, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Draw.Bold, 14, Draw.Res(this, "K.AlbumHeaderFg"));
            ctx.DrawText(ft, new Point(6, Bounds.Height - ft.Height - 2));
            ctx.FillRectangle(Draw.Res(this, "K.ArtistSplitter"), new Rect(ft.Width + 14, Bounds.Height - 6, Math.Max(0, Bounds.Width - ft.Width - 20), 1));
            return;
        }
        if (!selected && row.Index % 2 == 0) ctx.FillRectangle(Draw.Res(this, "K.ContentAlt"), new Rect(Bounds.Size));
        if (row.IsPlaying) Draw.Text(ctx, "◁", Draw.Face, 10, fg, 4, 12, Bounds.Height);
        double x = ColumnSet.Indent;
        foreach (var c in _cols.Columns)
        {
            Draw.Text(ctx, c.Get(row.Track!), Draw.Face, 13, fg, x + 4, c.Width - 10, Bounds.Height, c.Right);
            x += c.Width;
        }
    }
}

/// <summary>Column header: draws captions, drag a boundary to resize, click to sort (sorting not wired).</summary>
public sealed class TrackListHeader : Control
{
    readonly ColumnSet _cols;
    int _drag = -1; double _startX, _startW;
    public TrackListHeader(ColumnSet cols) { _cols = cols; Height = 26; ClipToBounds = true; }

    int BoundaryAt(double px)
    {
        double x = ColumnSet.Indent;
        for (int i = 0; i < _cols.Columns.Count; i++) { x += _cols.Columns[i].Width; if (Math.Abs(px - x) <= 4) return i; }
        return -1;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        var p = e.GetPosition(this).X;
        if (_drag >= 0) { _cols.Columns[_drag].Width = Math.Max(24, _startW + p - _startX); _cols.RaiseChanged(); InvalidateVisual(); return; }
        Cursor = BoundaryAt(p) >= 0 ? new Cursor(StandardCursorType.SizeWestEast) : Cursor.Default;
    }
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        var p = e.GetPosition(this).X; int b = BoundaryAt(p);
        if (b >= 0) { _drag = b; _startX = p; _startW = _cols.Columns[b].Width; e.Pointer.Capture(this); }
    }
    protected override void OnPointerReleased(PointerReleasedEventArgs e) { _drag = -1; e.Pointer.Capture(null); }

    public override void Render(DrawingContext ctx)
    {
        ctx.FillRectangle(Draw.Res(this, "K.ListHeaderBg"), new Rect(Bounds.Size));
        var fg = Draw.Res(this, "K.ListHeaderFg"); var line = Draw.Res(this, "K.GridLine");
        double x = ColumnSet.Indent;
        foreach (var c in _cols.Columns)
        {
            Draw.Text(ctx, c.Header, Draw.Face, 13, fg, x + 6, c.Width - 10, Bounds.Height);
            x += c.Width;
            ctx.FillRectangle(line, new Rect(x - 1, 5, 1, Bounds.Height - 10));
        }
        ctx.FillRectangle(line, new Rect(0, Bounds.Height - 1, Bounds.Width, 1));
    }
}

public sealed class GroupedTrackList : DockPanel
{
    public ColumnSet Columns { get; } = new();
    public ListBox List { get; }

    public GroupedTrackList()
    {
        var header = new TrackListHeader(Columns);
        SetDock(header, Dock.Top);
        Children.Add(header);
        List = new ListBox
        {
            Classes = { "plain", "tracks" },
            SelectionMode = SelectionMode.Multiple,
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
            ItemTemplate = new FuncDataTemplate<TrackRow>((_, _) => new TrackRowView(Columns)),
        };
        // Redraw rows when selection changes (rows draw their own selection text colour).
        List.SelectionChanged += (_, _) => { foreach (var v in List.GetVisualDescendants().OfType<TrackRowView>()) v.InvalidateVisual(); };
        Children.Add(List);
    }
}
