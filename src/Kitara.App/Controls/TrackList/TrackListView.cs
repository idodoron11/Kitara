using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Kitara.App.Frame;
using Kitara.Fields;
using Kitara.Library;
using Kitara.Platform;

namespace Kitara.App.Controls.TrackList;

/// <summary>
/// Kitara's track list: a custom-drawn, virtualised list of <b>Tracks</b>, built to scroll hundreds
/// of thousands of rows smoothly. It binds one immutable <see cref="TrackListRows"/> snapshot, never
/// a view model per row; only the visible rows are drawn, each by a pooled row control in a moving strip
/// (<see cref="TrackListBody"/>), with cell text drawn as glyph runs from the word shape cache
/// (<see cref="CellText"/>). Only rows whose look changed are redrawn. The selection
/// (<see cref="TrackSelection"/>) is kept by <b>Track</b>, so it survives a refresh of the rows.
/// While it scrolls, it pokes its <see cref="Wake"/> (the Windows wake-up timer) to keep frames on time.
/// </summary>
/// <remarks>
/// Milestone 02: the factory columns fitted to the panel (<see cref="ColumnFit"/>), mouse wheel and
/// scroll bar; click, Ctrl/Cmd-click and Shift-click select; arrow keys, Page Up/Down, Home and End
/// move the focus at once (nothing queues); Enter or a double-click runs
/// <see cref="ActivateCommand"/>; hover on unselected rows; the playing marker in the Status column;
/// read-only rating stars. Focus moves never change the selection. Milestone 07 adds sorting,
/// grouping, column changes and rating clicks.
/// </remarks>
public sealed class TrackListView : Control
{
    internal const string BackgroundKey = "K.ListBg";
    internal const string ForegroundKey = "K.ListFg";
    internal const string AlternateBackgroundKey = "K.ListAltBg";
    internal const string SelectionBackgroundKey = "K.ListSelectionBg";
    internal const string SelectionForegroundKey = "K.ListSelectionFg";
    internal const string HoverBackgroundKey = "K.ListHoverBg";
    internal const string StarKey = "K.ListStar";
    internal const string EmptyStarKey = "K.ListStarEmpty";
    internal const string HeaderBackgroundKey = "K.ListHeaderBg";
    internal const string HeaderForegroundKey = "K.ListHeaderFg";
    internal const string HeaderBorderKey = "K.ListHeaderBorder";

    private const int Stars = 5;

    public static readonly StyledProperty<TrackListRows?> RowsProperty =
        AvaloniaProperty.Register<TrackListView, TrackListRows?>(nameof(Rows));

    public static readonly StyledProperty<IReadOnlyList<TrackListColumn>?> ColumnsProperty =
        AvaloniaProperty.Register<TrackListView, IReadOnlyList<TrackListColumn>?>(nameof(Columns));

    /// <summary>Run with the row index when a row is double-clicked or Enter is pressed on the focused row.</summary>
    public static readonly StyledProperty<ICommand?> ActivateCommandProperty =
        AvaloniaProperty.Register<TrackListView, ICommand?>(nameof(ActivateCommand));

    /// <summary>The <b>Track</b> that is playing (or paused); the Status column marks its row.</summary>
    public static readonly StyledProperty<TrackId?> PlayingTrackProperty =
        AvaloniaProperty.Register<TrackListView, TrackId?>(nameof(PlayingTrack));

    /// <summary>Ctrl, or Cmd on macOS: the modifier that toggles a row and moves the focus alone.</summary>
    private static readonly KeyModifiers CommandModifier = Host.Os == HostOs.MacOS ? KeyModifiers.Meta : KeyModifiers.Control;

    private readonly TrackListHeader header;
    private readonly TrackListBody body;
    private readonly ScrollBar scrollBar;
    private readonly TrackSelection selection = new();
    private readonly Dictionary<string, IBrush> brushes = [];
    private CellText? text;
    private double cellPadding;
    private double[] widths = [];
    private Geometry? starGeometry;
    private Geometry? playingGeometry;
    private double starSize;
    private bool updatingScrollBar;

    // The focused row and the Shift range's anchor, kept by Track too so a refresh finds them again.
    private int focusRow = -1;
    private int anchorRow = -1;
    private TrackId? focusTrack;
    private TrackId? anchorTrack;
    private int hoverRow = -1;
    private double? pointerY;

    // Whether the focused row shows its focus cue: after a key move, not after a click.
    private bool focusCue;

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

    /// <summary>What a double-click or Enter on a row does with the selected <b>Tracks</b>; run without a parameter.</summary>
    public ICommand? ActivateCommand
    {
        get => GetValue(ActivateCommandProperty);
        set => SetValue(ActivateCommandProperty, value);
    }

    public TrackId? PlayingTrack
    {
        get => GetValue(PlayingTrackProperty);
        set => SetValue(PlayingTrackProperty, value);
    }

    /// <summary>The wake-up timer told about scrolling; the window sets the composition root's.</summary>
    internal IScrollWake Wake { get; set; } = IScrollWake.None;

    /// <summary>How many times a row has been drawn, for tests and measurements.</summary>
    internal long RowsDrawn { get; private set; }

    /// <summary>The height of a row and of the header, derived from the font's line height.</summary>
    public double RowHeight { get; private set; } = 1;

    /// <summary>How far the rows are scrolled, in device-independent pixels.</summary>
    public double VerticalOffset { get; private set; }

    /// <summary>The width of each column as fitted to the panel, in device-independent pixels.</summary>
    public IReadOnlyList<double> ColumnWidths => widths;

    /// <summary>The space between a cell's edge and its text.</summary>
    internal double CellPadding => cellPadding;

    /// <summary>The focused row (keys move from it, Enter plays it); -1 for none.</summary>
    internal int FocusedRow => focusRow;

    /// <summary>Whether the <b>Track</b> in <paramref name="row"/> is selected.</summary>
    internal bool IsSelected(int row) => Rows is { } rows && row >= 0 && row < rows.Count && selection.Contains(rows.TrackAt(row));

    /// <summary>The selected <b>Tracks</b> in view order, as they are now.</summary>
    public SelectedTracks SelectedTracks => Rows is { } rows ? new SelectedTracks(rows, selection, focusRow) : SelectedTracks.None;

    /// <summary>Whether <paramref name="point"/> (this control's coordinates) is on a row, not on the header, the scroll bar or below the rows.</summary>
    internal bool IsOnRow(Point point) =>
        body.Bounds.Contains(point) && RowAt(point.Y - body.Bounds.Y) is var row && row >= 0 && row < (Rows?.Count ?? 0);

    /// <summary>Where a menu asked for by key opens: at the focused row, or at the top of the rows when it is out of view.</summary>
    internal Rect MenuAnchor => focusRow >= 0 && body.Bounds.Contains(RowBounds(focusRow)) ? RowBounds(focusRow) : body.Bounds.WithHeight(0);

    /// <summary>Where <paramref name="row"/> is drawn, in this control's coordinates (it may lie outside the view).</summary>
    public Rect RowBounds(int row) =>
        new(body.Bounds.X, body.Bounds.Y + (row * RowHeight) - VerticalOffset, body.Bounds.Width, RowHeight);

    private double MaxOffset => Math.Max(0, ((Rows?.Count ?? 0) * RowHeight) - body.Bounds.Height);

    private int PageRows => Math.Max(1, (int)(body.Bounds.Height / RowHeight) - 1);

    private double StarPitch => starSize + 1;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == RowsProperty)
        {
            FindFocusAgain();
            SetOffset(VerticalOffset);
            UpdateScrollBar();
            body.InvalidateRows();
        }
        else if (change.Property == ColumnsProperty)
        {
            widths = [];
            InvalidateArrange();
            header.InvalidateVisual();
            body.InvalidateRows();
        }
        else if (change.Property == PlayingTrackProperty && Rows is { } rows)
        {
            var old = change.GetOldValue<TrackId?>();
            var now = change.GetNewValue<TrackId?>();
            body.InvalidateRows(row => rows.TrackAt(row) is var track && (track == old || track == now));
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
        FitColumns(contentWidth);
        header.Arrange(new Rect(0, 0, contentWidth, RowHeight));
        body.Arrange(new Rect(0, RowHeight, contentWidth, Math.Max(0, finalSize.Height - RowHeight)));
        scrollBar.Arrange(new Rect(contentWidth, RowHeight, barWidth, Math.Max(0, finalSize.Height - RowHeight)));
        SetOffset(VerticalOffset);
        UpdateScrollBar();
        return finalSize;
    }

    private void FitColumns(double contentWidth)
    {
        if (Columns is not { } columns) return;
        var fitted = ColumnFit.Fit(columns, contentWidth, TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
        if (fitted.AsSpan().SequenceEqual(widths)) return;
        widths = fitted;
        header.InvalidateVisual();
        body.InvalidateRows();
    }

    /// <summary>Scrolls by <paramref name="delta"/> device-independent pixels (positive: down).</summary>
    internal void ScrollBy(double delta)
    {
        Wake.Poke();
        SetOffset(VerticalOffset + delta);
    }

    /// <summary>
    /// A press on <paramref name="row"/> at <paramref name="x"/> (body coordinates). A press on the
    /// rating stars does nothing (owner rule: rating clicks never change the selection or the focus;
    /// setting a rating comes later). Otherwise a click selects the row alone, Ctrl/Cmd-click
    /// toggles it, Shift-click selects the range from the anchor (Ctrl/Cmd+Shift adds it), and a
    /// double-click runs <see cref="ActivateCommand"/>.
    /// </summary>
    internal void OnRowPressed(int row, double x, int clickCount, KeyModifiers modifiers)
    {
        if (Rows is not { } rows || IsOnStars(x)) return;
        Focus();
        if (focusCue)
        {
            focusCue = false;
            body.InvalidateRow(focusRow);
        }

        var command = modifiers.HasFlag(CommandModifier);
        var shift = modifiers.HasFlag(KeyModifiers.Shift);
        ChangeSelection(rows, () =>
        {
            if (shift && anchorRow >= 0)
            {
                selection.SelectRange(Range(rows, anchorRow, row), add: command);
                return;
            }

            if (command) selection.Toggle(rows.TrackAt(row));
            else selection.SelectOnly(rows.TrackAt(row));
            SetAnchor(rows, row);
        });
        SetFocus(rows, row);
        if (clickCount == 2) Activate(row);
    }

    /// <summary>
    /// A right press on <paramref name="row"/>, before its context menu opens: a selected row keeps
    /// the selection, so the menu acts on all of it; any other row is selected alone.
    /// </summary>
    internal void OnRowRightPressed(int row)
    {
        if (Rows is not { } rows) return;
        Focus();
        if (!IsSelected(row))
        {
            ChangeSelection(rows, () => selection.SelectOnly(rows.TrackAt(row)));
            SetAnchor(rows, row);
        }

        SetFocus(rows, row);
    }

    /// <summary>
    /// Moves the focus to <paramref name="row"/> and scrolls it into view, leaving the selection as
    /// it is: the path a screen reader or other programmatic focus move takes.
    /// </summary>
    internal void MoveFocus(int row)
    {
        if (Rows is not { } rows || row < 0 || row >= rows.Count) return;
        SetFocus(rows, row);
        ScrollIntoView(row);
    }

    /// <summary>Selects every row.</summary>
    public void SelectAll()
    {
        if (Rows is { } rows) ChangeSelection(rows, selection.SelectAll);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || Rows is not { Count: > 0 } rows) return;
        var command = e.KeyModifiers.HasFlag(CommandModifier);
        int? target = e.Key switch
        {
            Key.Up => focusRow - 1,
            Key.Down => focusRow + 1,
            Key.PageUp => focusRow - PageRows,
            Key.PageDown => Math.Max(focusRow, 0) + PageRows,
            Key.Home => 0,
            Key.End => rows.Count - 1,
            _ => null,
        };

        if (target is { } row)
        {
            MoveByKey(rows, Math.Clamp(row, 0, rows.Count - 1), e.KeyModifiers.HasFlag(KeyModifiers.Shift), command);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && focusRow >= 0)
        {
            Activate(focusRow);
            e.Handled = true;
        }
        else if (e.Key == Key.A && command)
        {
            SelectAll();
            e.Handled = true;
        }
    }

    /// <summary>
    /// A key move, applied at once from the current focus so jumps never queue: plain moves the
    /// focus and selects that row alone, Shift selects the range from the anchor (Ctrl/Cmd+Shift adds
    /// it), Ctrl/Cmd moves the focus alone.
    /// </summary>
    private void MoveByKey(TrackListRows rows, int row, bool shift, bool command)
    {
        Wake.Poke();
        focusCue = true;
        if (shift)
        {
            if (anchorRow < 0) SetAnchor(rows, Math.Max(focusRow, 0));
            ChangeSelection(rows, () => selection.SelectRange(Range(rows, anchorRow, row), add: command));
        }
        else if (!command)
        {
            ChangeSelection(rows, () => selection.SelectOnly(rows.TrackAt(row)));
            SetAnchor(rows, row);
        }

        SetFocus(rows, row);
        ScrollIntoView(row);
    }

    /// <summary>Runs <see cref="ActivateCommand"/> on the selection, which first becomes <paramref name="row"/> alone when that is not in it.</summary>
    private void Activate(int row)
    {
        if (Rows is not { } rows) return;
        if (!IsSelected(row))
        {
            ChangeSelection(rows, () => selection.SelectOnly(rows.TrackAt(row)));
            SetAnchor(rows, row);
        }

        if (ActivateCommand is { } command && command.CanExecute(null)) command.Execute(null);
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        body.InvalidateRow(focusRow);
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        body.InvalidateRow(focusRow);
    }

    /// <summary>The pointer is over the rows at <paramref name="y"/> (body coordinates), or has left them (null).</summary>
    internal void PointerAt(double? y)
    {
        pointerY = y;
        UpdateHover();
    }

    // Only an unselected row changes look under the pointer: a selected row keeps the selection colour.
    private void UpdateHover()
    {
        var row = pointerY is { } y ? RowAt(y) : -1;
        if (row >= (Rows?.Count ?? 0)) row = -1;
        if (row == hoverRow) return;
        var old = hoverRow;
        hoverRow = row;
        if (!IsSelected(old)) body.InvalidateRow(old);
        if (!IsSelected(row)) body.InvalidateRow(row);
    }

    /// <summary>The row at <paramref name="y"/> in body coordinates (it may be past the last row).</summary>
    internal int RowAt(double y) => (int)Math.Floor((y + VerticalOffset) / RowHeight);

    /// <summary>Whether <paramref name="x"/> (body coordinates) falls on a Rating column's stars.</summary>
    internal bool IsOnStars(double x)
    {
        if (Columns is not { } columns || widths.Length != columns.Count) return false;
        double left = 0;
        for (var c = 0; c < columns.Count; c++)
        {
            if (columns[c].Field == FieldCode.Rating)
            {
                var stars = left + cellPadding;
                if (x >= stars && x < stars + Math.Min(StarPitch * Stars, widths[c] - cellPadding)) return true;
            }

            left += widths[c];
        }

        return false;
    }

    private static IEnumerable<TrackId> Range(TrackListRows rows, int from, int to)
    {
        var (low, high) = from <= to ? (from, to) : (to, from);
        for (var row = low; row <= high; row++) yield return rows.TrackAt(row);
    }

    private void SetAnchor(TrackListRows rows, int row)
    {
        anchorRow = row;
        anchorTrack = rows.TrackAt(row);
    }

    private void SetFocus(TrackListRows rows, int row)
    {
        var old = focusRow;
        focusRow = row;
        focusTrack = rows.TrackAt(row);
        if (!focusCue) return;
        body.InvalidateRow(old);
        body.InvalidateRow(row);
    }

    // After a refresh the focused and anchor Tracks may sit in other rows (or be gone).
    private void FindFocusAgain()
    {
        var rows = Rows;
        focusRow = RowOf(rows, focusTrack);
        anchorRow = RowOf(rows, anchorTrack);
        if (focusRow < 0) focusTrack = null;
        if (anchorRow < 0) anchorTrack = null;
    }

    private static int RowOf(TrackListRows? rows, TrackId? track)
    {
        if (rows is null || track is not { } wanted) return -1;
        for (var row = 0; row < rows.Count; row++)
        {
            if (rows.TrackAt(row) == wanted) return row;
        }

        return -1;
    }

    private void ScrollIntoView(int row)
    {
        var top = row * RowHeight;
        var viewport = body.Bounds.Height;
        if (top < VerticalOffset) SetOffset(top);
        else if (top + RowHeight > VerticalOffset + viewport) SetOffset(top + RowHeight - viewport);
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

    /// <summary>
    /// Draws one row: its whole bounds filled (so blank areas take clicks) in the selection colour,
    /// the hover colour (unselected rows only) or the plain or alternate colour; then its visible
    /// cells (the playing marker, text or rating stars) and, after a key move, the focus cue.
    /// </summary>
    internal void DrawRow(DrawingContext context, int row, Size size)
    {
        if (Rows is not { } rows || row >= rows.Count || Columns is not { } columns || text is null) return;
        RowsDrawn++;
        var track = rows.TrackAt(row);
        var selected = selection.Contains(track);
        var background = selected ? SelectionBackgroundKey
            : row == hoverRow ? HoverBackgroundKey
            : row % 2 == 1 ? AlternateBackgroundKey : BackgroundKey;
        context.FillRectangle(Brush(background), new Rect(size));
        if (widths.Length != columns.Count) return;

        var foreground = Brush(selected ? SelectionForegroundKey : ForegroundKey);
        double x = 0;
        for (var c = 0; c < columns.Count && x < size.Width; c++)
        {
            var column = columns[c];
            if (column.Field is null)
            {
                if (track == PlayingTrack) DrawPlayingMarker(context, foreground, x, widths[c], size.Height);
            }
            else if (column.Field == FieldCode.Rating)
            {
                DrawStars(context, rows.Value(row, c).Rating, x, widths[c], size.Height);
            }
            else
            {
                DrawCell(context, foreground, rows.Text(row, c), column, x, widths[c], size.Height);
            }

            x += widths[c];
        }

        if (focusCue && row == focusRow && IsFocused)
        {
            var pen = new Pen(Brush(ForegroundKey), 1, DashStyle.Dot);
            context.DrawRectangle(null, pen, new Rect(size).Deflate(0.5));
        }
    }

    /// <summary>Draws the column titles across the header.</summary>
    internal void DrawHeaderCells(DrawingContext context, Size size, IBrush brush)
    {
        if (Columns is not { } columns || text is null || widths.Length != columns.Count) return;
        double x = 0;
        for (var c = 0; c < columns.Count && x < size.Width; c++)
        {
            DrawCell(context, brush, columns[c].Header, columns[c], x, widths[c], size.Height);
            x += widths[c];
        }
    }

    private void DrawCell(DrawingContext context, IBrush brush, string cellText, TrackListColumn column, double x, double width, double height)
    {
        var cell = new Rect(x + cellPadding, 0, Math.Max(0, width - (2 * cellPadding)), height);
        text!.Draw(context, brush, cellText, cell, column.Alignment);
    }

    // A play triangle centred in the Status column.
    private void DrawPlayingMarker(DrawingContext context, IBrush brush, double x, double width, double height)
    {
        var bounds = playingGeometry!.Bounds;
        var left = Math.Round(x + ((width - bounds.Width) / 2));
        var top = Math.Round((height - bounds.Height) / 2);
        using (context.PushClip(new Rect(x, 0, width, height)))
        using (context.PushTransform(Matrix.CreateTranslation(left, top)))
        {
            context.DrawGeometry(brush, null, playingGeometry);
        }
    }

    /// <summary>
    /// Five stars for a rating of 0-100 in steps of 10 (one step per half star): the rated part in the
    /// star colour, the rest in the empty-star colour. An unrated <b>Track</b> shows no stars.
    /// </summary>
    private void DrawStars(DrawingContext context, int? rating, double x, double width, double height)
    {
        if (rating is not { } value) return;
        var halves = value / 10;
        var top = Math.Round((height - starSize) / 2);
        using (context.PushClip(new Rect(x, 0, width, height)))
        {
            for (var star = 0; star < Stars; star++)
            {
                var left = Math.Round(x + cellPadding + (star * StarPitch));
                using (context.PushTransform(Matrix.CreateTranslation(left, top)))
                {
                    var filled = Math.Clamp(halves - (2 * star), 0, 2);
                    if (filled < 2) context.DrawGeometry(Brush(EmptyStarKey), null, starGeometry!);
                    if (filled == 0) continue;
                    using (context.PushClip(new Rect(0, 0, starSize * filled / 2, starSize)))
                    {
                        context.DrawGeometry(Brush(StarKey), null, starGeometry!);
                    }
                }
            }
        }
    }

    private void EnsureText()
    {
        if (text is not null) return;
        var family = GetValue(TextElement.FontFamilyProperty);
        var fontSize = GetValue(TextElement.FontSizeProperty);
        text = new CellText(new Typeface(family), fontSize);
        var lineHeight = FrameMetrics.Measure(family, fontSize).LineHeight;
        // A row is a line and five eighths (26 px at a 16 px line, the factory row height).
        RowHeight = Math.Round(lineHeight * 13 / 8);
        cellPadding = Math.Max(1, Math.Round(lineHeight / 4));
        // Stars three quarters of a line high (12 px at a 16 px line), 1 px apart.
        starSize = Math.Max(5, Math.Round(lineHeight * 3 / 4));
        starGeometry = StarGeometry(starSize);
        playingGeometry = PlayingGeometry(Math.Max(5, Math.Round(lineHeight * 5 / 8)));
        header.InvalidateVisual();
        body.InvalidateRows();
    }

    // A five-pointed star filling a size x size square, point up.
    private static StreamGeometry StarGeometry(double size)
    {
        var geometry = new StreamGeometry();
        using var context = geometry.Open();
        var centre = new Point(size / 2, size * 0.53);
        var outer = size / 2;
        var inner = outer * 0.4;
        for (var i = 0; i < 10; i++)
        {
            var radius = i % 2 == 0 ? outer : inner;
            var angle = (Math.PI / 5 * i) - (Math.PI / 2);
            var point = new Point(centre.X + (radius * Math.Cos(angle)), centre.Y + (radius * Math.Sin(angle)));
            if (i == 0) context.BeginFigure(point, isFilled: true);
            else context.LineTo(point);
        }

        context.EndFigure(isClosed: true);
        return geometry;
    }

    // A play triangle size high, pointing right.
    private static StreamGeometry PlayingGeometry(double size)
    {
        var geometry = new StreamGeometry();
        using var context = geometry.Open();
        context.BeginFigure(new Point(0, 0), isFilled: true);
        context.LineTo(new Point(size * 0.8, size / 2));
        context.LineTo(new Point(0, size));
        context.EndFigure(isClosed: true);
        return geometry;
    }

    private void SetOffset(double offset)
    {
        offset = Math.Clamp(offset, 0, MaxOffset);
        if (offset == VerticalOffset) return;
        VerticalOffset = offset;
        UpdateScrollBar();
        body.InvalidateArrange();
        UpdateHover();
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
