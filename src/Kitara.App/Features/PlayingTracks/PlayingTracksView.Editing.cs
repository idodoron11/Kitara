using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Kitara.Platform;
using Kitara.Playback;

namespace Kitara.App.Features.PlayingTracks;

/// <summary><b>Entries</b> dragged to another place.</summary>
/// <param name="After">The Entry they go after; null for the start of what is shown.</param>
public sealed record EntryMove(IReadOnlyList<EntryId> Entries, EntryId? After);

// Removing and dragging rows. The list itself changes later, when Now Playing has done it.
public sealed partial class PlayingTracksView
{
    /// <summary>How far the pointer moves with the button held before the rows go with it.</summary>
    private const double DragThreshold = 4;

    private static readonly TimeSpan ScrollInterval = TimeSpan.FromMilliseconds(50);

    /// <summary>Whether only the playing <b>Entry</b> and the <b>Upcoming entries</b> show: nothing goes before the playing one then.</summary>
    public static readonly StyledProperty<bool> ShowsUpcomingProperty =
        AvaloniaProperty.Register<PlayingTracksView, bool>(nameof(ShowsUpcoming));

    private readonly DispatcherTimer scrollTimer = new() { Interval = ScrollInterval };
    private int pressedRow = -1; // while the left button is held on it
    private double pressedAt;
    private bool selectsOnRelease; // the press was on one of several selected rows, which may be dragged together
    private Point dragPoint;
    private bool isDragging;
    private int dropRow = -1; // the dragged rows go before it; -1 for nowhere

    /// <summary>Raised when the user dropped the selected rows elsewhere.</summary>
    public event EventHandler<EntryMove>? RowsMoved;

    /// <summary>Raised when the user removes the selected rows.</summary>
    public event EventHandler<IReadOnlyList<EntryId>>? RowsRemoved;

    public bool ShowsUpcoming
    {
        get => GetValue(ShowsUpcomingProperty);
        set => SetValue(ShowsUpcomingProperty, value);
    }

    /// <summary>The selected <b>Entries</b>, in the order shown.</summary>
    public IReadOnlyList<EntryId> SelectedEntries() => [.. Entries.Select(entry => entry.Id).Where(Selection.Contains)];

    /// <summary>Removes the selected <b>Entries</b>, and selects the first after them, or without one the last before.</summary>
    public void RemoveSelected()
    {
        var removed = SelectedEntries();
        if (removed.Count == 0) return;
        var from = Math.Max(FocusedRow, 0);
        var rows = Enumerable.Range(from, RowCount - from).Concat(Enumerable.Range(0, from).Reverse());
        if (rows.Cast<int?>().FirstOrDefault(row => !IsSelected(row!.Value)) is { } next) SelectForUser(KeyAt(next));
        else SelectNone();
        RowsRemoved?.Invoke(this, removed);
    }

    /// <summary>Select all means the rows of then, not what the list holds later; an empty list has nothing selected.</summary>
    private void KeepSelection(IReadOnlyList<Entry> before)
    {
        if (Entries.Count == 0) Selection.Clear();
        else Selection.Settle(before.Select(entry => entry.Id));
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (isDragging && e.Key == Key.Escape)
        {
            EndPress();
            e.Handled = true;
        }
        else if (e.KeyModifiers == KeyModifiers.None && (e.Key == Key.Delete || (e.Key == Key.Back && Host.Os == HostOs.MacOS)))
        {
            RemoveSelected();
            e.Handled = true;
        }

        base.OnKeyDown(e);
    }

    internal override void OnRowPressed(int row, double x, int clickCount, KeyModifiers modifiers)
    {
        EndPress();
        selectsOnRelease = modifiers == KeyModifiers.None && clickCount == 1 && IsSelected(row);
        if (selectsOnRelease) Focus();
        else base.OnRowPressed(row, x, clickCount, modifiers);
        (pressedRow, pressedAt) = (row, x);
    }

    internal override void OnRowsDragged(Point from, Point point)
    {
        if (pressedRow < 0) return;
        dragPoint = point;
        if (!isDragging)
        {
            var moved = point - from;
            if (Math.Max(Math.Abs(moved.X), Math.Abs(moved.Y)) < DragThreshold || !IsSelected(pressedRow)) return;
            isDragging = true;
            scrollTimer.Tick += OnScrollTick;
            scrollTimer.Start();
        }

        FindDropRow();
    }

    internal override void OnRowReleased(bool dropped)
    {
        var (row, x, selects, to) = (pressedRow, pressedAt, selectsOnRelease && !isDragging, dropRow);
        EndPress();
        if (!dropped) return;
        if (selects && row >= 0 && row < RowCount) base.OnRowPressed(row, x, clickCount: 1, KeyModifiers.None);
        else if (to >= 0 && to <= RowCount) RowsMoved?.Invoke(this, new EntryMove(SelectedEntries(), to == 0 ? null : KeyAt(to - 1)));
    }

    /// <summary>Forgets the press, and the drag it became.</summary>
    private void EndPress()
    {
        (pressedRow, selectsOnRelease, isDragging) = (-1, false, false);
        scrollTimer.Stop();
        scrollTimer.Tick -= OnScrollTick;
        SetDropRow(-1);
    }

    /// <summary>The rows go between the two nearest the pointer; nowhere while it is beside them.</summary>
    private void FindDropRow()
    {
        if (dragPoint.X < 0 || dragPoint.X > Bounds.Width)
        {
            SetDropRow(-1);
            return;
        }

        var y = Math.Clamp(dragPoint.Y, 0, Body.Bounds.Height);
        var first = ShowsUpcoming && RowCount > 0 && KeyAt(0) == PlayingEntry ? 1 : 0;
        SetDropRow(Math.Clamp(RowAt(y + (RowHeight / 2)), first, RowCount));
    }

    private void SetDropRow(int row)
    {
        if (row == dropRow) return;
        var old = dropRow;
        dropRow = row;
        Body.InvalidateRows(shown => shown == row || shown == row - 1 || (old >= 0 && (shown == old || shown == old - 1)));
    }

    // Held above or below the rows, the pointer scrolls them.
    private void OnScrollTick(object? sender, EventArgs e)
    {
        var direction = dragPoint.Y < 0 ? -1 : dragPoint.Y > Body.Bounds.Height ? 1 : 0;
        if (direction == 0) return;
        ScrollBy(direction * RowHeight);
        FindDropRow();
    }

    /// <summary>The line where the dragged rows go: half of it at the foot of the row above, half at the head of the row below.</summary>
    private void DrawDropMark(DrawingContext context, int row, Size size)
    {
        if (dropRow < 0) return;
        var brush = Brush(ForegroundKey);
        if (row == dropRow) context.FillRectangle(brush, new Rect(0, 0, size.Width, 1));
        if (row == dropRow - 1) context.FillRectangle(brush, new Rect(0, size.Height - 1, size.Width, 1));
    }
}
