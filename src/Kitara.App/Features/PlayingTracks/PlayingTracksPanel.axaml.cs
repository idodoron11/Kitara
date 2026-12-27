using Avalonia;
using Avalonia.Controls;
using Kitara.App.Commands;
using Kitara.App.Controls.TrackList;
using Kitara.Playback;

namespace Kitara.App.Features.PlayingTracks;

/// <summary>
/// The Playing Tracks <b>Panel</b>, over a <see cref="PlayingTracksViewModel"/>. It needs nothing of the
/// window or <b>Region</b> it is in.
/// </summary>
public sealed partial class PlayingTracksPanel : UserControl
{
    public PlayingTracksPanel()
    {
        InitializeComponent();
        Rows.UserSelected += (_, _) => ViewModel?.OnUserSelected();
        Rows.RowsMoved += (_, move) => ViewModel?.Move(move.Entries, move.After);
        Rows.RowsRemoved += (_, entries) => ViewModel?.Remove(entries);
    }

    private PlayingTracksViewModel? ViewModel => DataContext as PlayingTracksViewModel;

    /// <summary>What the rows poke while they scroll.</summary>
    internal IScrollWake Wake
    {
        get => Rows.Wake;
        set => Rows.Wake = value;
    }

    /// <summary>Where a menu asked for by key opens, in this control's coordinates.</summary>
    internal Rect MenuAnchor => Rows.MenuAnchor.Translate(Rows.TranslatePoint(default, this) ?? default);

    /// <summary>Selects every row.</summary>
    public void SelectAll() => Rows.SelectAll();

    /// <summary>What the context menu has to know of the selected <b>Entries</b>.</summary>
    public PlayingTracksSelection SelectionForMenu() => ViewModel?.SelectionForMenu(Rows.SelectedEntries()) ?? new PlayingTracksSelection();

    /// <summary>Takes the selected <b>Entries</b> out of the list, and selects the one that follows them.</summary>
    public void RemoveSelected() => Rows.RemoveSelected();

    /// <summary>Makes the <b>Queued entries</b> among the selected ordinary ones.</summary>
    public void RemoveSelectedFromQueue() => ViewModel?.RemoveFromQueue(Rows.SelectedEntries());

    /// <summary>Puts each of the selected <b>Entries</b> on the <b>Skip list</b>, or takes it off.</summary>
    public void ToggleSkipSelected() => ViewModel?.ToggleSkip(Rows.SelectedEntries());

    /// <summary>Takes out all <b>Entries</b> before the first selected one; nothing when none is selected.</summary>
    public void ClearBeforeSelected() => ViewModel?.ClearBefore(Rows.SelectedEntries());

    /// <summary>Has playback stop after the selected <b>Entry</b>, or clears that when it is set for any.</summary>
    public void ToggleStopAfterSelected() => ViewModel?.ToggleStopAfter(Rows.SelectedEntries());

    /// <summary>Brings the playing <b>Entry</b>'s row into view.</summary>
    public void ScrollToPlaying() => Rows.ScrollToPlaying();
}
