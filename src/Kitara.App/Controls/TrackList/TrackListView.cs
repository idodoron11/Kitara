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
/// (<see cref="TrackListBody"/>), with cell text drawn as glyph runs from the word shape cache
/// (<see cref="CellText"/>). Only rows whose look changed are redrawn. The selection
/// (<see cref="TrackSelection"/>) is kept by <b>Track</b>, so it survives a refresh of the rows.
/// While it scrolls, the Windows wake-up timer (<see cref="ScrollWake"/>) keeps frames on time.
/// </summary>
/// <remarks>
/// Milestone 02: columns at their factory widths, mouse wheel and scroll bar, click selects,
/// double-click runs <see cref="ActivateCommand"/>. Ticket 13 adds auto-fit widths, keys,
/// Ctrl/Shift selection, hover, the playing marker and rating stars; milestone 07 sorting, grouping
/// and column changes.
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
    private readonly TrackSelection selection = new();
    private readonly Dictionary<string, IBrush> brushes = [];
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
        ResourcesChanged += (_, _) => OnThemeChanged(this, EventArgs.Empty);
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

    /// <summary>The wake-up timer told about scrolling; tests replace it.</summary>
    internal ScrollWake Wake { get; set; } = ScrollWake.Shared;

    /// <summary>How many times a row has been drawn, for tests and measurements.</summary>
    internal long RowsDrawn { get; private set; }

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

    // A theme change redraws everything with the new brushes.
    private void OnThemeChanged(object? sender, EventArgs e)
    {
        brushes.Clear();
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
    internal void ScrollBy(double delta)
    {
        Wake.Poke();
        SetOffset(VerticalOffset + delta);
    }

    internal void OnRowPressed(int row, int clickCount)
    {
        if (Rows is not { } rows) return;
        Focus();
        ChangeSelection(rows, () => selection.SelectOnly(rows.TrackAt(row)));
        if (clickCount == 2 && ActivateCommand is { } command && command.CanExecute(row)) command.Execute(row);
    }

    /// <summary>Changes the selection and redraws only the visible rows whose selected state changed.</summary>
    private void ChangeSelection(TrackListRows rows, Action change)
    {
        var before = body.ShownRows().Where(row => selection.Contains(rows.TrackAt(row))).ToHashSet();
        change();
        body.InvalidateRows(row => before.Contains(row) != selection.Contains(rows.TrackAt(row)));
    }

    /// <summary>The theme brush for <paramref name="key"/>, looked up once per theme.</summary>
    internal IBrush Brush(string key)
    {
        if (brushes.TryGetValue(key, out var brush)) return brush;
        brush = this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush found ? found : Brushes.Magenta;
        brushes[key] = brush;
        return brush;
    }

    /// <summary>Draws one row: its whole bounds filled (so blank areas take clicks), then its visible cells.</summary>
    internal void DrawRow(DrawingContext context, int row, Size size)
    {
        if (Rows is not { } rows || row >= rows.Count || Columns is not { } columns || text is null) return;
        RowsDrawn++;
        var selected = selection.Contains(rows.TrackAt(row));
        var background = selected ? SelectionBackgroundKey : row % 2 == 1 ? AlternateBackgroundKey : BackgroundKey;
        context.FillRectangle(Brush(background), new Rect(size));
        var foreground = Brush(selected ? SelectionForegroundKey : ForegroundKey);
        double x = 0;
        for (var c = 0; c < columns.Count && x < size.Width; c++)
        {
            DrawCell(context, foreground, rows.Text(row, c), columns[c], x, size.Height);
            x += columns[c].Width;
        }
    }

    /// <summary>Draws the column titles across the header.</summary>
    internal void DrawHeaderCells(DrawingContext context, Size size, IBrush brush)
    {
        if (Columns is not { } columns || text is null) return;
        double x = 0;
        for (var c = 0; c < columns.Count && x < size.Width; c++)
        {
            DrawCell(context, brush, columns[c].Header, columns[c], x, size.Height);
            x += columns[c].Width;
        }
    }

    private void DrawCell(DrawingContext context, IBrush brush, string cellText, TrackListColumn column, double x, double height)
    {
        var cell = new Rect(x + cellPadding, 0, Math.Max(0, column.Width - (2 * cellPadding)), height);
        text!.Draw(context, brush, cellText, cell, column.Alignment);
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
        if (!updatingScrollBar && e.Property == RangeBase.ValueProperty)
        {
            Wake.Poke();
            SetOffset(scrollBar.Value);
        }
    }
}
