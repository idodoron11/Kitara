using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Kitara.Settings;

namespace Kitara.App;

// The right-hand column, which holds the Playing Tracks Panel.
public sealed partial class MainWindow
{
    private const double MinPlayingTracksWidth = 120;
    private const double MinContentWidth = 200;

    private ColumnDefinition PlayingTracksColumn => Columns.ColumnDefinitions[2];

    /// <summary>Keeps room for the content beside the column however wide the window is, and remembers a width the user drags it to.</summary>
    private void SetUpPlayingTracksColumn()
    {
        PlayingTracksColumn.MinWidth = MinPlayingTracksWidth;
        Columns.ColumnDefinitions[0].MinWidth = MinContentWidth;
        Columns.SizeChanged += (_, e) => PlayingTracksColumn.MaxWidth = Math.Max(MinPlayingTracksWidth, e.NewSize.Width - MinContentWidth - 1);
        PlayingTracksSplitter.AddHandler(Thumb.DragCompletedEvent, (_, _) => StorePlayingTracksWidth());
    }

    /// <summary>Stores the column's width as <b>UI state</b>: what the user chose, also while a small window keeps it narrower.</summary>
    private void StorePlayingTracksWidth()
    {
        var width = PlayingTracksColumn.Width.Value;
        if (_settings is { } settings && settings.Get(UiStateSettings.PlayingTracksWidth) != width) settings.Set(UiStateSettings.PlayingTracksWidth, width);
    }
}
