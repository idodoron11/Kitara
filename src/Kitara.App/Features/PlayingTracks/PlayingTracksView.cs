using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Kitara.App.Controls.TrackList;
using Kitara.Playback;

namespace Kitara.App.Features.PlayingTracks;

/// <summary>
/// The rows of the Playing Tracks <b>Panel</b>: an <b>Entry</b> each, its title and time over its
/// artist. The playing Entry has a speaker before its title, with both lines indented by it; the same
/// <b>Track</b> in another Entry has none. An Entry on the <b>Skip list</b> has a box with a dash there. Rows are known by Entry, so selecting one of two Entries of
/// a Track leaves the other alone. A double-click or Enter runs <see cref="PlayCommand"/>, Delete
/// removes the selected Entries, and dragging moves them.
/// </summary>
public sealed partial class PlayingTracksView() : RowsView<EntryId>("PlayingTracksScrollBar")
{
    private const string BackgroundKey = "K.PanelListBg";
    private const string ForegroundKey = "K.PanelListFg";
    private const string SelectionBackgroundKey = "K.PanelListSelectionBg";
    private const string SelectionForegroundKey = "K.PanelListSelectionFg";
    private const string HoverBackgroundKey = "K.PanelListHoverBg";

    /// <summary>How many rows are read at a time, so a scroll reads seldom.</summary>
    private const int ReadBlock = 100;

    /// <summary>The size of the grid the speaker and the skip mark are drawn on.</summary>
    private const double MarkGrid = 12;

    public static readonly StyledProperty<IReadOnlyList<Entry>> EntriesProperty =
        AvaloniaProperty.Register<PlayingTracksView, IReadOnlyList<Entry>>(nameof(Entries), []);

    public static readonly StyledProperty<EntryId?> PlayingEntryProperty =
        AvaloniaProperty.Register<PlayingTracksView, EntryId?>(nameof(PlayingEntry));

    /// <summary>The <b>Entries</b> on the <b>Skip list</b>.</summary>
    public static readonly StyledProperty<IReadOnlySet<EntryId>?> SkippedProperty =
        AvaloniaProperty.Register<PlayingTracksView, IReadOnlySet<EntryId>?>(nameof(Skipped));

    /// <summary>Whether the playing <b>Entry</b>'s speaker is silent: it does not play now.</summary>
    public static readonly StyledProperty<bool> IsSilentProperty =
        AvaloniaProperty.Register<PlayingTracksView, bool>(nameof(IsSilent));

    public static readonly StyledProperty<PlayingHighlight> HighlightProperty =
        AvaloniaProperty.Register<PlayingTracksView, PlayingHighlight>(nameof(Highlight));

    public static readonly StyledProperty<EntryTexts?> TextsProperty =
        AvaloniaProperty.Register<PlayingTracksView, EntryTexts?>(nameof(Texts));

    /// <summary>Run with the <see cref="EntryId"/> of the row that is double-clicked, or focused when Enter is pressed.</summary>
    public static readonly StyledProperty<ICommand?> PlayCommandProperty =
        AvaloniaProperty.Register<PlayingTracksView, ICommand?>(nameof(PlayCommand));

    private static readonly Geometry Speaker = Geometry.Parse("M0.5 4.5 H2.5 L5.5 1.5 V10.5 L2.5 7.5 H0.5 Z");
    private static readonly Geometry Waves = Geometry.Parse("M7.5 4 A2.8 2.8 0 0 1 7.5 8 M9 2 A5.4 5.4 0 0 1 9 10");

    private static readonly Geometry SkipMark = Geometry.Parse("M0.5 0.5 H11.5 V11.5 H0.5 Z M3.5 6 H8.5");

    private double gap;
    private double markSize;
    private (int First, int Last) read = (0, -1); // the blocks last asked for
    private (int First, int Count) shown;

    public IReadOnlyList<Entry> Entries
    {
        get => GetValue(EntriesProperty);
        set => SetValue(EntriesProperty, value);
    }

    /// <summary>The playing <b>Entry</b>, also while paused or stopped.</summary>
    public EntryId? PlayingEntry
    {
        get => GetValue(PlayingEntryProperty);
        set => SetValue(PlayingEntryProperty, value);
    }

    public IReadOnlySet<EntryId>? Skipped
    {
        get => GetValue(SkippedProperty);
        set => SetValue(SkippedProperty, value);
    }

    public bool IsSilent
    {
        get => GetValue(IsSilentProperty);
        set => SetValue(IsSilentProperty, value);
    }

    /// <summary>How the playing <b>Entry</b>'s row is set off besides its speaker.</summary>
    public PlayingHighlight Highlight
    {
        get => GetValue(HighlightProperty);
        set => SetValue(HighlightProperty, value);
    }

    /// <summary>What the rows show.</summary>
    public EntryTexts? Texts
    {
        get => GetValue(TextsProperty);
        set => SetValue(TextsProperty, value);
    }

    public ICommand? PlayCommand
    {
        get => GetValue(PlayCommandProperty);
        set => SetValue(PlayCommandProperty, value);
    }

    internal override int RowCount => Entries.Count;

    internal override string EmptyBackgroundKey => BackgroundKey;

    private protected override EntryId KeyAt(int row) => Entries[row].Id;

    /// <summary>Brings the playing <b>Entry</b>'s row into view, in the middle when it is not in view already.</summary>
    public void ScrollToPlaying()
    {
        if (RowOf(PlayingEntry) is >= 0 and var row) ScrollToMiddle(row);
    }

    private protected override void Activate(int row)
    {
        if (PlayCommand is { } command && command.CanExecute(KeyAt(row))) command.Execute(KeyAt(row));
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == EntriesProperty)
        {
            read = (0, -1);
            KeepSelection(change.GetOldValue<IReadOnlyList<Entry>>());
            FindRowsAgain();
        }
        else if (change.Property == TextsProperty)
        {
            if (change.GetOldValue<EntryTexts?>() is { } old) old.Changed -= OnTextsChanged;
            if (change.GetNewValue<EntryTexts?>() is { } now) now.Changed += OnTextsChanged;
            read = (0, -1);
            Body.InvalidateRows();
        }
        else if (change.Property == PlayingEntryProperty)
        {
            RedrawRowsOf(change.GetOldValue<EntryId?>());
            RedrawRowsOf(PlayingEntry);
            SelectPlaying();
        }
        else if (change.Property == HighlightProperty)
        {
            RedrawRowsOf(PlayingEntry);
            SelectPlaying();
        }
        else if (change.Property == SkippedProperty)
        {
            Body.InvalidateRows(_ => true);
        }
        else if (change.Property == IsSilentProperty)
        {
            RedrawRowsOf(PlayingEntry);
        }
    }

    private void SelectPlaying()
    {
        if (Highlight == PlayingHighlight.SelectRow && PlayingEntry is { } playing) SelectForUser(playing);
    }

    private void OnTextsChanged(object? sender, EventArgs e) => Body.InvalidateRows(_ => true);

    private void RedrawRowsOf(EntryId? entry) => Body.InvalidateRows(row => row < RowCount && KeyAt(row) == entry);

    internal override void OnRowsShown(int first, int count)
    {
        var blocks = (first / ReadBlock, (first + count - 1) / ReadBlock);
        if (Texts is not { } texts || (blocks == read && (first, count) == shown)) return;
        (read, shown) = (blocks, (first, count));
        var start = blocks.Item1 * ReadBlock;
        texts.Show(Rows(first, count), Rows(start, Math.Min(RowCount, (blocks.Item2 + 1) * ReadBlock) - start));
    }

    private Entry[] Rows(int first, int count)
    {
        var rows = new Entry[count];
        for (var i = 0; i < count; i++) rows[i] = Entries[first + i];
        return rows;
    }

    private protected override void TakeLineHeight(double lineHeight)
    {
        gap = Math.Max(1, Math.Round(lineHeight / 4));
        // Two lines, with a gap above and below.
        RowHeight = (2 * Math.Ceiling(lineHeight)) + (2 * gap);
        markSize = Math.Max(5, Math.Round(lineHeight * 3 / 4));
    }

    private protected override void DrawRow(DrawingContext context, int row, Size size)
    {
        if (row >= RowCount || Text is null) return;
        var entry = Entries[row];
        var selected = IsSelected(row);
        var playing = entry.Id == PlayingEntry;
        context.FillRectangle(Brush(selected ? SelectionBackgroundKey : row == HoverRow ? HoverBackgroundKey : BackgroundKey), new Rect(size));

        var foreground = selected ? SelectionForegroundKey
            : playing && Highlight == PlayingHighlight.ColourText ? TrackListView.PlayingForegroundKey
            : ForegroundKey;
        var text = Texts?.Of(entry) ?? new EntryText("", "", "");
        var line = (size.Height - (2 * gap)) / 2;
        var left = 2 * gap;
        var right = size.Width - (2 * gap);
        var timeWidth = Text.WidthOf(text.Time);
        Text.Draw(context, Brush(foreground), text.Time, new Rect(Math.Max(left, right - timeWidth), gap, Math.Min(timeWidth, Math.Max(0, right - left)), line), HorizontalAlignment.Right);
        if (playing || Skipped?.Contains(entry.Id) == true)
        {
            DrawMark(context, Brush(foreground), new Point(left, gap + Math.Round((line - markSize) / 2)), playing ? IsSilent ? [Speaker] : [Speaker, Waves] : [SkipMark]);
            left += markSize + gap;
        }

        var titleEnd = timeWidth > 0 ? right - timeWidth - (2 * gap) : right;
        Text.Draw(context, Brush(foreground), text.Title, new Rect(left, gap, Math.Max(0, titleEnd - left), line), HorizontalAlignment.Left);
        Text.Draw(context, SecondaryBrush(foreground), text.Artist, new Rect(left, gap + line, Math.Max(0, right - left), line), HorizontalAlignment.Left);
        DrawFocusCue(context, row, size, ForegroundKey);
        DrawDropMark(context, row, size);
    }

    private void DrawMark(DrawingContext context, IBrush brush, Point at, ReadOnlySpan<Geometry> mark)
    {
        var pen = new Pen(brush, 1);
        using (context.PushTransform(Matrix.CreateScale(markSize / MarkGrid, markSize / MarkGrid) * Matrix.CreateTranslation(at.X, at.Y)))
        {
            foreach (var lines in mark) context.DrawGeometry(null, pen, lines);
        }
    }
}
