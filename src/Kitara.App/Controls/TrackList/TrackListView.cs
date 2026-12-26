using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Kitara.Fields;
using Kitara.Library;

namespace Kitara.App.Controls.TrackList;

/// <summary>
/// Kitara's track list: a custom-drawn, virtualised list of <b>Tracks</b>, built to scroll hundreds
/// of thousands of rows smoothly (<see cref="RowsView"/>). It binds one immutable
/// <see cref="TrackListRows"/> snapshot, never a view model per row, and draws cell text as glyph runs
/// from the word shape cache (<see cref="CellText"/>). The selection is kept by <b>Track</b>.
/// </summary>
/// <remarks>
/// Milestone 02: the factory columns fitted to the panel (<see cref="ColumnFit"/>); the playing marker
/// in the Status column; read-only rating stars. Milestone 07 adds sorting, grouping, column changes
/// and rating clicks.
/// </remarks>
public sealed class TrackListView : RowsView<TrackId>
{
    internal const string BackgroundKey = "K.ListBg";
    internal const string ForegroundKey = "K.ListFg";
    internal const string AlternateBackgroundKey = "K.ListAltBg";
    internal const string SelectionBackgroundKey = "K.ListSelectionBg";
    internal const string SelectionForegroundKey = "K.ListSelectionFg";
    internal const string HoverBackgroundKey = "K.ListHoverBg";
    internal const string PlayingForegroundKey = "K.PlayingFg";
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

    public static readonly StyledProperty<PlayingHighlight> HighlightProperty =
        AvaloniaProperty.Register<TrackListView, PlayingHighlight>(nameof(Highlight));

    private readonly TrackListHeader header;
    private double cellPadding;
    private double[] widths = [];
    private Geometry? starGeometry;
    private Geometry? playingGeometry;
    private double starSize;

    public TrackListView() : base("TrackListScrollBar")
    {
        header = new TrackListHeader(this);
        AddPart(header);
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

    /// <summary>How the <see cref="PlayingTrack"/>'s row is set off besides its marker.</summary>
    public PlayingHighlight Highlight
    {
        get => GetValue(HighlightProperty);
        set => SetValue(HighlightProperty, value);
    }

    internal override int RowCount => Rows?.Count ?? 0;

    internal override string EmptyBackgroundKey => BackgroundKey;

    private protected override TrackId KeyAt(int row) => Rows!.TrackAt(row);

    /// <summary>The width of each column as fitted to the panel, in device-independent pixels.</summary>
    public IReadOnlyList<double> ColumnWidths => widths;

    /// <summary>The space between a cell's edge and its text.</summary>
    internal double CellPadding => cellPadding;

    /// <summary>The selected <b>Tracks</b> in view order, as they are now.</summary>
    public SelectedTracks SelectedTracks => Rows is { } rows ? new SelectedTracks(rows, Selection, FocusedRow) : SelectedTracks.None;

    private double StarPitch => starSize + 1;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == RowsProperty)
        {
            FindRowsAgain();
        }
        else if (change.Property == ColumnsProperty)
        {
            widths = [];
            InvalidateArrange();
            header.InvalidateVisual();
            Body.InvalidateRows();
        }
        else if (change.Property == PlayingTrackProperty)
        {
            RedrawRowsOf(change.GetOldValue<TrackId?>());
            RedrawRowsOf(PlayingTrack);
            SelectPlaying();
        }
        else if (change.Property == HighlightProperty)
        {
            RedrawRowsOf(PlayingTrack);
            SelectPlaying();
        }
    }

    private void RedrawRowsOf(TrackId? track) => Body.InvalidateRows(row => row < RowCount && KeyAt(row) == track);

    private void SelectPlaying()
    {
        if (Highlight == PlayingHighlight.SelectRow && PlayingTrack is { } playing) SelectForUser(playing);
    }

    private protected override double ArrangeAbove(double width)
    {
        FitColumns(width);
        header.Arrange(new Rect(0, 0, width, RowHeight));
        return RowHeight;
    }

    private protected override void InvalidateAbove() => header.InvalidateVisual();

    private void FitColumns(double contentWidth)
    {
        if (Columns is not { } columns) return;
        var fitted = ColumnFit.Fit(columns, contentWidth, TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
        if (fitted.AsSpan().SequenceEqual(widths)) return;
        widths = fitted;
        header.InvalidateVisual();
        Body.InvalidateRows();
    }

    /// <summary>
    /// A press on the rating stars does nothing (owner rule: rating clicks never change the selection
    /// or the focus; setting a rating comes later).
    /// </summary>
    private protected override bool SelectsAt(double x) => !IsOnStars(x);

    /// <summary>Runs <see cref="ActivateCommand"/> on the selection, which first becomes <paramref name="row"/> alone when that is not in it.</summary>
    private protected override void Activate(int row)
    {
        SelectUnlessSelected(row);
        if (ActivateCommand is { } command && command.CanExecute(null)) command.Execute(null);
    }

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

    /// <summary>
    /// Draws one row: its whole bounds filled (so blank areas take clicks) in the selection colour,
    /// the hover colour (unselected rows only) or the plain or alternate colour; then its visible
    /// cells (the playing marker, text or rating stars) and, after a key move, the focus cue.
    /// </summary>
    private protected override void DrawRow(DrawingContext context, int row, Size size)
    {
        if (Rows is not { } rows || row >= rows.Count || Columns is not { } columns || Text is null) return;
        var track = rows.TrackAt(row);
        var selected = Selection.Contains(track);
        var background = selected ? SelectionBackgroundKey
            : row == HoverRow ? HoverBackgroundKey
            : row % 2 == 1 ? AlternateBackgroundKey : BackgroundKey;
        context.FillRectangle(Brush(background), new Rect(size));
        if (widths.Length != columns.Count) return;

        var foreground = Brush(selected ? SelectionForegroundKey
            : track == PlayingTrack && Highlight == PlayingHighlight.ColourText ? PlayingForegroundKey
            : ForegroundKey);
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

        DrawFocusCue(context, row, size, ForegroundKey);
    }

    /// <summary>Draws the column titles across the header.</summary>
    internal void DrawHeaderCells(DrawingContext context, Size size, IBrush brush)
    {
        if (Columns is not { } columns || Text is null || widths.Length != columns.Count) return;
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
        Text!.Draw(context, brush, cellText, cell, column.Alignment);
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

    private protected override void TakeLineHeight(double lineHeight)
    {
        // A row is a line and five eighths (26 px at a 16 px line, the factory row height).
        RowHeight = Math.Round(lineHeight * 13 / 8);
        cellPadding = Math.Max(1, Math.Round(lineHeight / 4));
        // Stars three quarters of a line high (12 px at a 16 px line), 1 px apart.
        starSize = Math.Max(5, Math.Round(lineHeight * 3 / 4));
        starGeometry = StarGeometry(starSize);
        playingGeometry = PlayingGeometry(Math.Max(5, Math.Round(lineHeight * 5 / 8)));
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
}
