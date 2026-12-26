using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Kitara.App.Frame;
using Kitara.Platform;

namespace Kitara.App.Controls.TrackList;

/// <summary>
/// A custom-drawn, virtualised list of equally high rows, built to scroll hundreds of thousands of
/// them smoothly: only the visible rows are drawn, each by a pooled row control in a moving strip
/// (<see cref="RowsBody"/>), and only rows whose look changed are redrawn. It holds what does not
/// depend on what a row is: scrolling, hover, the theme's brushes and the sizes that follow the font.
/// While it scrolls, it pokes its <see cref="Wake"/> (the Windows wake-up timer) to keep frames on time.
/// </summary>
public abstract class RowsView : Control
{
    /// <summary>How much of its colour the text beside the main text of a row keeps, over the row's background.</summary>
    private const double SecondaryOpacity = 0.4;

    private readonly ScrollBar scrollBar;
    private readonly Dictionary<string, IBrush> brushes = [];
    private readonly Dictionary<string, IBrush> secondaryBrushes = [];
    private bool updatingScrollBar;
    private double? pointerY;

    private protected RowsView(string scrollBarName)
    {
        Focusable = true;
        Body = new RowsBody(this);
        scrollBar = new ScrollBar
        {
            Name = scrollBarName,
            Orientation = Orientation.Vertical,
            AllowAutoHide = false,
        };
        scrollBar.PropertyChanged += OnScrollBarPropertyChanged;
        ActualThemeVariantChanged += OnThemeChanged;
        ResourcesChanged += (_, _) => OnThemeChanged(this, EventArgs.Empty);
        AddPart(Body);
        AddPart(scrollBar);
    }

    /// <summary>The wake-up timer told about scrolling; the window sets the composition root's.</summary>
    internal IScrollWake Wake { get; set; } = IScrollWake.None;

    /// <summary>How many times a row has been drawn, for tests and measurements.</summary>
    internal long RowsDrawn { get; private set; }

    /// <summary>The height of a row, derived from the font's line height.</summary>
    public double RowHeight { get; private protected set; } = 1;

    /// <summary>How far the rows are scrolled, in device-independent pixels.</summary>
    public double VerticalOffset { get; private set; }

    /// <summary>How many rows there are.</summary>
    internal abstract int RowCount { get; }

    /// <summary>The theme key of the colour behind and below the rows.</summary>
    internal abstract string EmptyBackgroundKey { get; }

    /// <summary>The controls that draw the rows.</summary>
    private protected RowsBody Body { get; }

    /// <summary>Draws cell text in the list's font; null until the first layout.</summary>
    private protected CellText? Text { get; private set; }

    /// <summary>The row under the pointer; -1 for none.</summary>
    private protected int HoverRow { get; private set; } = -1;

    /// <summary>Where <paramref name="row"/> is drawn, in this control's coordinates (it may lie outside the view).</summary>
    public Rect RowBounds(int row) =>
        new(Body.Bounds.X, Body.Bounds.Y + (row * RowHeight) - VerticalOffset, Body.Bounds.Width, RowHeight);

    /// <summary>Whether <paramref name="point"/> (this control's coordinates) is on a row, not on a header, the scroll bar or below the rows.</summary>
    internal bool IsOnRow(Point point) =>
        Body.Bounds.Contains(point) && RowAt(point.Y - Body.Bounds.Y) is var row && row >= 0 && row < RowCount;

    private double MaxOffset => Math.Max(0, (RowCount * RowHeight) - Body.Bounds.Height);

    private protected int PageRows => Math.Max(1, (int)(Body.Bounds.Height / RowHeight) - 1);

    /// <summary>Whether <paramref name="row"/> is selected; false for none (-1).</summary>
    internal abstract bool IsSelected(int row);

    /// <summary>Draws <paramref name="row"/>, its whole bounds filled so blank areas take clicks. It may lie past the last row while the rows change.</summary>
    private protected abstract void DrawRow(DrawingContext context, int row, Size size);

    /// <summary>A left press on <paramref name="row"/> at <paramref name="x"/> (body coordinates).</summary>
    internal abstract void OnRowPressed(int row, double x, int clickCount, KeyModifiers modifiers);

    /// <summary>The pointer moves to <paramref name="point"/> with the left button held since it was pressed on a row at <paramref name="from"/> (both body coordinates).</summary>
    internal virtual void OnRowsDragged(Point from, Point point)
    {
    }

    /// <summary>The left button pressed on a row is released, or (<paramref name="dropped"/> false) the press ends in another way.</summary>
    internal virtual void OnRowReleased(bool dropped)
    {
    }

    /// <summary>A right press on <paramref name="row"/>, before its context menu opens.</summary>
    internal abstract void OnRowRightPressed(int row);

    /// <summary>Takes the sizes that follow the font, <see cref="RowHeight"/> among them, from its line height.</summary>
    private protected abstract void TakeLineHeight(double lineHeight);

    /// <summary>Arranges what is above the rows across <paramref name="width"/>, and returns its height.</summary>
    private protected virtual double ArrangeAbove(double width) => 0;

    /// <summary>Redraws what is above the rows.</summary>
    private protected virtual void InvalidateAbove()
    {
    }

    /// <summary>The rows <paramref name="first"/> and the <paramref name="count"/> - 1 after it are in view now.</summary>
    internal virtual void OnRowsShown(int first, int count)
    {
    }

    private protected void AddPart(Control part)
    {
        VisualChildren.Add(part);
        LogicalChildren.Add(part);
    }

    /// <summary>Draws one row, for its row control.</summary>
    internal void Draw(DrawingContext context, int row, Size size)
    {
        RowsDrawn++;
        DrawRow(context, row, size);
    }

    /// <summary>The rows changed: keeps the scroll position as far as there are rows, and redraws.</summary>
    private protected void ShowNewRows()
    {
        SetOffset(VerticalOffset);
        UpdateScrollBar();
        Body.InvalidateRows();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextElement.FontFamilyProperty || change.Property == TextElement.FontSizeProperty)
        {
            Text = null;
            InvalidateMeasure();
        }
    }

    // A theme change redraws everything with the new brushes.
    private void OnThemeChanged(object? sender, EventArgs e)
    {
        brushes.Clear();
        secondaryBrushes.Clear();
        InvalidateAbove();
        Body.InvalidateVisual();
        Body.InvalidateRows();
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
        var top = ArrangeAbove(contentWidth);
        Body.Arrange(new Rect(0, top, contentWidth, Math.Max(0, finalSize.Height - top)));
        scrollBar.Arrange(new Rect(contentWidth, top, barWidth, Math.Max(0, finalSize.Height - top)));
        SetOffset(VerticalOffset);
        UpdateScrollBar();
        return finalSize;
    }

    private void EnsureText()
    {
        if (Text is not null) return;
        var family = GetValue(TextElement.FontFamilyProperty);
        var fontSize = GetValue(TextElement.FontSizeProperty);
        Text = new CellText(new Typeface(family), fontSize);
        TakeLineHeight(FrameMetrics.Measure(family, fontSize).LineHeight);
        InvalidateAbove();
        Body.InvalidateRows();
    }

    /// <summary>Scrolls by <paramref name="delta"/> device-independent pixels (positive: down).</summary>
    internal void ScrollBy(double delta)
    {
        Wake.Poke();
        SetOffset(VerticalOffset + delta);
    }

    /// <summary>Scrolls no further than needed to show all of <paramref name="row"/>.</summary>
    private protected void ScrollIntoView(int row)
    {
        var top = row * RowHeight;
        var viewport = Body.Bounds.Height;
        if (top < VerticalOffset) SetOffset(top);
        else if (top + RowHeight > VerticalOffset + viewport) SetOffset(top + RowHeight - viewport);
    }

    /// <summary>Scrolls <paramref name="row"/> to the middle of the view, unless all of it shows already.</summary>
    private protected void ScrollToMiddle(int row)
    {
        var top = row * RowHeight;
        var viewport = Body.Bounds.Height;
        if (top < VerticalOffset || top + RowHeight > VerticalOffset + viewport) SetOffset(top - ((viewport - RowHeight) / 2));
    }

    /// <summary>The row at <paramref name="y"/> in body coordinates (it may be past the last row).</summary>
    internal int RowAt(double y) => (int)Math.Floor((y + VerticalOffset) / RowHeight);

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
        if (row >= RowCount) row = -1;
        if (row == HoverRow) return;
        var old = HoverRow;
        HoverRow = row;
        if (!IsSelected(old)) Body.InvalidateRow(old);
        if (!IsSelected(row)) Body.InvalidateRow(row);
    }

    /// <summary>The theme brush for <paramref name="key"/>, looked up once per theme.</summary>
    internal IBrush Brush(string key)
    {
        if (brushes.TryGetValue(key, out var brush)) return brush;
        brush = this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush found ? found : Brushes.Magenta;
        brushes[key] = brush;
        return brush;
    }

    /// <summary>The brush of secondary text on a row whose main text has the theme brush <paramref name="key"/>: the same colour at 40 %.</summary>
    private protected IBrush SecondaryBrush(string key)
    {
        if (secondaryBrushes.TryGetValue(key, out var brush)) return brush;
        brush = Brush(key) is ISolidColorBrush { Color: var color } ? new Avalonia.Media.Immutable.ImmutableSolidColorBrush(color, SecondaryOpacity) : Brush(key);
        secondaryBrushes[key] = brush;
        return brush;
    }

    private void SetOffset(double offset)
    {
        offset = Math.Clamp(offset, 0, MaxOffset);
        if (offset == VerticalOffset) return;
        VerticalOffset = offset;
        UpdateScrollBar();
        Body.InvalidateArrange();
        UpdateHover();
    }

    private void UpdateScrollBar()
    {
        updatingScrollBar = true;
        try
        {
            var viewport = Body.Bounds.Height;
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

/// <summary>
/// A <see cref="RowsView"/> whose rows can be selected and moved through by mouse and keys. Each row
/// has a key; the selection (<see cref="RowSelection{TKey}"/>), the focused row and a Shift range's
/// anchor are kept by key, so they survive a refresh of the rows.
/// </summary>
/// <remarks>
/// Click, Ctrl/Cmd-click and Shift-click select; arrow keys, Page Up/Down, Home and End move the focus
/// at once (nothing queues) and select the row; Enter or a double-click activates it.
/// </remarks>
public abstract class RowsView<TKey> : RowsView
    where TKey : struct, IEquatable<TKey>
{
    /// <summary>Ctrl, or Cmd on macOS: the modifier that toggles a row and moves the focus alone.</summary>
    private static readonly KeyModifiers CommandModifier = Host.Os == HostOs.MacOS ? KeyModifiers.Meta : KeyModifiers.Control;

    // The focused row and the Shift range's anchor, kept by key too so a refresh finds them again.
    private int anchorRow = -1;
    private TKey? focusKey;
    private TKey? anchorKey;

    // Whether the focused row shows its focus cue: after a key move, not after a click.
    private bool focusCue;

    private protected RowsView(string scrollBarName) : base(scrollBarName)
    {
    }

    /// <summary>Raised after the user selected rows, or took some out of the selection, by mouse, keys or select all.</summary>
    public event EventHandler? UserSelected;

    /// <summary>The focused row (keys move from it, Enter activates it); -1 for none.</summary>
    internal int FocusedRow { get; private set; } = -1;

    private protected RowSelection<TKey> Selection { get; } = new();

    /// <summary>Whether <paramref name="row"/> shows the focus cue now.</summary>
    private protected bool ShowsFocusCue(int row) => focusCue && row == FocusedRow && IsFocused;

    /// <summary>The key of <paramref name="row"/>, which exists.</summary>
    private protected abstract TKey KeyAt(int row);

    /// <summary>A double-click or Enter on <paramref name="row"/>.</summary>
    private protected abstract void Activate(int row);

    /// <summary>Whether a press at <paramref name="x"/> (body coordinates) selects the row.</summary>
    private protected virtual bool SelectsAt(double x) => true;

    internal override bool IsSelected(int row) => row >= 0 && row < RowCount && Selection.Contains(KeyAt(row));

    /// <summary>Where a menu asked for by key opens: at the focused row, or at the top of the rows when it is out of view.</summary>
    internal Rect MenuAnchor => FocusedRow >= 0 && Body.Bounds.Contains(RowBounds(FocusedRow)) ? RowBounds(FocusedRow) : Body.Bounds.WithHeight(0);

    /// <summary>
    /// A click selects the row alone, Ctrl/Cmd-click toggles it, Shift-click selects the range from
    /// the anchor (Ctrl/Cmd+Shift adds it), and a double-click activates it.
    /// </summary>
    internal override void OnRowPressed(int row, double x, int clickCount, KeyModifiers modifiers)
    {
        if (!SelectsAt(x)) return;
        Focus();
        if (focusCue)
        {
            focusCue = false;
            Body.InvalidateRow(FocusedRow);
        }

        var command = modifiers.HasFlag(CommandModifier);
        var shift = modifiers.HasFlag(KeyModifiers.Shift);
        ChangeSelection(() =>
        {
            if (shift && anchorRow >= 0)
            {
                Selection.SelectRange(Range(anchorRow, row), add: command);
                return;
            }

            if (command) Selection.Toggle(KeyAt(row));
            else Selection.SelectOnly(KeyAt(row));
            SetAnchor(row);
        });
        SetFocus(row);
        if (clickCount == 2) Activate(row);
    }

    /// <summary>A selected row keeps the selection, so the menu acts on all of it; any other row is selected alone.</summary>
    internal override void OnRowRightPressed(int row)
    {
        Focus();
        SelectUnlessSelected(row);
        SetFocus(row);
    }

    private protected void SelectUnlessSelected(int row)
    {
        if (IsSelected(row)) return;
        ChangeSelection(() => Selection.SelectOnly(KeyAt(row)));
        SetAnchor(row);
    }

    /// <summary>
    /// Moves the focus to <paramref name="row"/> and scrolls it into view, leaving the selection as
    /// it is: the path a screen reader or other programmatic focus move takes.
    /// </summary>
    internal void MoveFocus(int row)
    {
        if (row < 0 || row >= RowCount) return;
        SetFocus(row);
        ScrollIntoView(row);
    }

    /// <summary>Selects every row.</summary>
    public void SelectAll() => ChangeSelection(Selection.SelectAll);

    /// <summary>
    /// Selects the row with <paramref name="key"/> alone and moves the focus there, also when it only
    /// comes into the list later. Not the user's doing: it does not scroll or raise <see cref="UserSelected"/>.
    /// </summary>
    private protected void SelectForUser(TKey key)
    {
        RedrawChanged(() => Selection.SelectOnly(key));
        Body.InvalidateRow(FocusedRow);
        (focusKey, anchorKey) = (key, key);
        FocusedRow = anchorRow = RowOf(key);
        Body.InvalidateRow(FocusedRow);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || RowCount == 0) return;
        var command = e.KeyModifiers.HasFlag(CommandModifier);
        int? target = e.Key switch
        {
            Key.Up => FocusedRow - 1,
            Key.Down => FocusedRow + 1,
            Key.PageUp => FocusedRow - PageRows,
            Key.PageDown => Math.Max(FocusedRow, 0) + PageRows,
            Key.Home => 0,
            Key.End => RowCount - 1,
            _ => null,
        };

        if (target is { } row)
        {
            MoveByKey(Math.Clamp(row, 0, RowCount - 1), e.KeyModifiers.HasFlag(KeyModifiers.Shift), command);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && FocusedRow >= 0)
        {
            Activate(FocusedRow);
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
    private void MoveByKey(int row, bool shift, bool command)
    {
        Wake.Poke();
        focusCue = true;
        if (shift)
        {
            if (anchorRow < 0) SetAnchor(Math.Max(FocusedRow, 0));
            ChangeSelection(() => Selection.SelectRange(Range(anchorRow, row), add: command));
        }
        else if (!command)
        {
            ChangeSelection(() => Selection.SelectOnly(KeyAt(row)));
            SetAnchor(row);
        }

        SetFocus(row);
        ScrollIntoView(row);
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        Body.InvalidateRow(FocusedRow);
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        Body.InvalidateRow(FocusedRow);
    }

    /// <summary>Draws the focus cue over <paramref name="row"/> when it shows it.</summary>
    private protected void DrawFocusCue(DrawingContext context, int row, Size size, string foregroundKey)
    {
        if (!ShowsFocusCue(row)) return;
        context.DrawRectangle(null, new Pen(Brush(foregroundKey), 1, DashStyle.Dot), new Rect(size).Deflate(0.5));
    }

    private IEnumerable<TKey> Range(int from, int to)
    {
        var (low, high) = from <= to ? (from, to) : (to, from);
        for (var row = low; row <= high; row++) yield return KeyAt(row);
    }

    private void SetAnchor(int row)
    {
        anchorRow = row;
        anchorKey = KeyAt(row);
    }

    private void SetFocus(int row)
    {
        var old = FocusedRow;
        FocusedRow = row;
        focusKey = KeyAt(row);
        if (!focusCue) return;
        Body.InvalidateRow(old);
        Body.InvalidateRow(row);
    }

    /// <summary>After a refresh: finds the rows that now have the focused and the anchor key, or none, and redraws.</summary>
    private protected void FindRowsAgain()
    {
        FocusedRow = RowOf(focusKey);
        anchorRow = RowOf(anchorKey);
        ShowNewRows();
    }

    /// <summary>The first row with <paramref name="key"/>; -1 when there is none.</summary>
    private protected int RowOf(TKey? key)
    {
        if (key is not { } wanted) return -1;
        for (var row = 0; row < RowCount; row++)
        {
            if (KeyAt(row).Equals(wanted)) return row;
        }

        return -1;
    }

    private void ChangeSelection(Action change)
    {
        RedrawChanged(change);
        UserSelected?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Selects nothing. Not the user's doing: it does not raise <see cref="UserSelected"/>.</summary>
    private protected void SelectNone() => RedrawChanged(Selection.Clear);

    /// <summary>Changes the selection and redraws only the visible rows whose selected state changed.</summary>
    private void RedrawChanged(Action change)
    {
        var before = Body.ShownRows().Where(IsSelected).ToHashSet();
        change();
        Body.InvalidateRows(row => before.Contains(row) != IsSelected(row));
    }
}
