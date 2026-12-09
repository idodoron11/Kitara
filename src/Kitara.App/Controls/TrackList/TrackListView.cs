using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Kitara.App.Frame;
using Kitara.Library;

namespace Kitara.App.Controls.TrackList;

/// <summary>
/// Kitara's track list: a custom-drawn, virtualised list of <b>Tracks</b> (Track list prototype V2's
/// design, written fresh). It binds one immutable <see cref="TrackListRows"/> snapshot, never a view
/// model per row; only the visible rows are drawn, each by a pooled row control in a moving strip
/// (<see cref="TrackListBody"/>), with cell text drawn as cached glyph runs (<see cref="CellText"/>).
/// The selection is kept by <b>Track</b>, so it survives a refresh of the rows.
/// </summary>
/// <remarks>
/// Milestone 02, ticket 03: columns at their factory widths, mouse wheel and scroll bar, click
/// selects, double-click runs <see cref="ActivateCommand"/>. Tickets 12 and 13 add the word shape
/// cache, the Windows wake-up timer, auto-fit widths, keys, Ctrl/Shift selection, hover, the playing
/// marker and rating stars; milestone 07 sorting, grouping and column changes.
/// </remarks>
public sealed class TrackListView : Control
{
    internal const string BackgroundKey = "K.ListBg";
    internal const string ForegroundKey = "K.ListFg";
    internal const string AlternateBackgroundKey = "K.ListAltBg";
    internal const string SelectionBackgroundKey = "K.ListSelectionBg";
    internal const string SelectionForegroundKey = "K.ListSelectionFg";
    internal const string HeaderBackgroundKey = "K.ListHeaderBg";
    internal const string HeaderForegroundKey = "K.ListHeaderFg";
    internal const string HeaderBorderKey = "K.ListHeaderBorder";

    public static readonly StyledProperty<TrackListRows?> RowsProperty =
        AvaloniaProperty.Register<TrackListView, TrackListRows?>(nameof(Rows));

    public static readonly StyledProperty<IReadOnlyList<TrackListColumn>?> ColumnsProperty =
        AvaloniaProperty.Register<TrackListView, IReadOnlyList<TrackListColumn>?>(nameof(Columns));

    /// <summary>Run with the row index when a row is double-clicked.</summary>
    public static readonly StyledProperty<ICommand?> ActivateCommandProperty =
        AvaloniaProperty.Register<TrackListView, ICommand?>(nameof(ActivateCommand));

    private readonly TrackListHeader header;
    private readonly TrackListBody body;
    private readonly ScrollBar scrollBar;
    private readonly HashSet<TrackId> selection = [];
    private CellText? text;
    private double cellPadding;
    private bool updatingScrollBar;

    public TrackListView()
    {
        Focusable = true;
        header = new TrackListHeader(this);
        body = new TrackListBody(this);
        scrollBar = new ScrollBar
        {
            Name = "TrackListScrollBar",
            Orientation = Orientation.Vertical,
            AllowAutoHide = false,
        };
        scrollBar.PropertyChanged += OnScrollBarPropertyChanged;
        ActualThemeVariantChanged += OnThemeChanged;
        foreach (var child in new Control[] { header, body, scrollBar })
        {
            VisualChildren.Add(child);
            LogicalChildren.Add(child);
        }
    }

    public TrackListRows? Rows
    {
        get => GetValue(RowsProperty);
        set => SetValue(RowsProperty, value);
    }

    public IReadOnlyList<TrackListColumn>? Columns
    {
        get => GetValue(ColumnsProperty);
        set => SetValue(ColumnsProperty, value);
    }

    public ICommand? ActivateCommand
    {
        get => GetValue(ActivateCommandProperty);
        set => SetValue(ActivateCommandProperty, value);
    }

    /// <summary>The height of a row and of the header, derived from the font's line height.</summary>
    public double RowHeight { get; private set; } = 1;

    /// <summary>How far the rows are scrolled, in device-independent pixels.</summary>
    public double VerticalOffset { get; private set; }

    /// <summary>Where <paramref name="row"/> is drawn, in this control's coordinates (it may lie outside the view).</summary>
    public Rect RowBounds(int row) =>
        new(body.Bounds.X, body.Bounds.Y + (row * RowHeight) - VerticalOffset, body.Bounds.Width, RowHeight);

    private double MaxOffset => Math.Max(0, ((Rows?.Count ?? 0) * RowHeight) - body.Bounds.Height);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == RowsProperty || change.Property == ColumnsProperty)
        {
            SetOffset(VerticalOffset);
            UpdateScrollBar();
            header.InvalidateVisual();
            body.InvalidateRows();
        }
        else if (change.Property == TextElement.FontFamilyProperty || change.Property == TextElement.FontSizeProperty)
        {
            text = null;
            InvalidateMeasure();
        }
    }

    // A theme change redraws everything: brushes are looked up when drawing.
    private void OnThemeChanged(object? sender, EventArgs e)
    {
        header.InvalidateVisual();
        body.InvalidateVisual();
        body.InvalidateRows();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        EnsureText();
        scrollBar.Measure(availableSize);
        return default;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        EnsureText();
        var barWidth = scrollBar.DesiredSize.Width;
        var contentWidth = Math.Max(0, finalSize.Width - barWidth);
        header.Arrange(new Rect(0, 0, contentWidth, RowHeight));
        body.Arrange(new Rect(0, RowHeight, contentWidth, Math.Max(0, finalSize.Height - RowHeight)));
        scrollBar.Arrange(new Rect(contentWidth, RowHeight, barWidth, Math.Max(0, finalSize.Height - RowHeight)));
        SetOffset(VerticalOffset);
        UpdateScrollBar();
        return finalSize;
    }

    /// <summary>Scrolls by <paramref name="delta"/> device-independent pixels (positive: down).</summary>
    internal void ScrollBy(double delta) => SetOffset(VerticalOffset + delta);

    internal void OnRowPressed(int row, int clickCount)
    {
        if (Rows is not { } rows) return;
        Focus();
        selection.Clear();
        selection.Add(rows.TrackAt(row));
        body.InvalidateRows();
        if (clickCount == 2 && ActivateCommand is { } command && command.CanExecute(row)) command.Execute(row);
    }

    internal IBrush Brush(string key) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : Brushes.Magenta;

    /// <summary>Draws one row: its whole bounds filled (so blank areas take clicks), then its cells.</summary>
    internal void DrawRow(DrawingContext context, int row, Size size)
    {
        if (Rows is not { } rows || row >= rows.Count) return;
        var selected = selection.Contains(rows.TrackAt(row));
        var background = selected ? SelectionBackgroundKey : row % 2 == 1 ? AlternateBackgroundKey : BackgroundKey;
        context.FillRectangle(Brush(background), new Rect(size));
        DrawCells(context, size, Brush(selected ? SelectionForegroundKey : ForegroundKey), (_, column) => rows.Text(row, column));
    }

    /// <summary>Draws the text of each visible column across a row of <paramref name="size"/>.</summary>
    internal void DrawCells(DrawingContext context, Size size, IBrush brush, Func<TrackListColumn, int, string> textOf)
    {
        if (Columns is not { } columns || text is null) return;
        double x = 0;
        for (var c = 0; c < columns.Count && x < size.Width; c++)
        {
            var column = columns[c];
            var cell = new Rect(x + cellPadding, 0, Math.Max(0, column.Width - (2 * cellPadding)), size.Height);
            text.Draw(context, brush, textOf(column, c), cell, column.Alignment);
            x += column.Width;
        }
    }

    private void EnsureText()
    {
        if (text is not null) return;
        var family = GetValue(TextElement.FontFamilyProperty);
        var fontSize = GetValue(TextElement.FontSizeProperty);
        text = new CellText(new Typeface(family), fontSize);
        var lineHeight = FrameMetrics.Measure(family, fontSize).LineHeight;
        // A row is a line and five eighths (26 px at a 16 px line, as in the prototype).
        RowHeight = Math.Round(lineHeight * 13 / 8);
        cellPadding = Math.Max(1, Math.Round(lineHeight / 4));
        header.InvalidateVisual();
        body.InvalidateRows();
    }

    private void SetOffset(double offset)
    {
        offset = Math.Clamp(offset, 0, MaxOffset);
        if (offset == VerticalOffset) return;
        VerticalOffset = offset;
        UpdateScrollBar();
        body.InvalidateArrange();
    }

    private void UpdateScrollBar()
    {
        updatingScrollBar = true;
        try
        {
            var viewport = body.Bounds.Height;
            scrollBar.Maximum = MaxOffset;
            scrollBar.ViewportSize = viewport;
            scrollBar.LargeChange = Math.Max(RowHeight, viewport - RowHeight);
            scrollBar.SmallChange = RowHeight;
            scrollBar.Value = VerticalOffset;
            scrollBar.IsEnabled = MaxOffset > 0;
        }
        finally
        {
            updatingScrollBar = false;
        }
    }

    private void OnScrollBarPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (!updatingScrollBar && e.Property == RangeBase.ValueProperty) SetOffset(scrollBar.Value);
    }
}
