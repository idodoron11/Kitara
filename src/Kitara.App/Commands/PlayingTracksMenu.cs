using Avalonia.Input;

namespace Kitara.App.Commands;

/// <summary>What the Playing Tracks <b>Panel</b>'s context menu has to know of the selected <b>Entries</b> and the list.</summary>
public sealed record PlayingTracksSelection
{
    /// <summary>How many are selected.</summary>
    public int Count { get; init; }

    /// <summary><b>Queued entries</b> are among them.</summary>
    public bool HasQueued { get; init; }

    /// <summary>The first of them is on the <b>Skip list</b>.</summary>
    public bool IsSkipped { get; init; }

    /// <summary>One is selected, and its turn to play comes or is now, so playback can stop after it.</summary>
    public bool WillPlay { get; init; }

    /// <summary>The title of the Entry that playback stops after; null when none is set.</summary>
    public string? StopsAfter { get; init; }
}

/// <summary>The Playing Tracks <b>Panel</b>'s context menu. Like the <b>Main menu</b>, it shows only what works now.</summary>
public static class PlayingTracksMenu
{
    /// <summary>Makes the selected <b>Queued entries</b> ordinary ones; a menu-only action.</summary>
    public const string RemoveFromQueue = "PlayingTracks.RemoveFromQueue";

    /// <summary>Has playback stop after the selected <b>Entry</b>, or clears that; a menu-only action.</summary>
    public const string StopAfter = "PlayingTracks.StopAfter";

    /// <summary>Removes the selected <b>Entries</b> from the list; a menu-only action.</summary>
    public const string Remove = "PlayingTracks.Remove";

    /// <summary>The most characters of a title the menu shows.</summary>
    private const int TitleLength = 30;

    private static readonly Hotkey RemoveKey = new(Key.Delete, KeyModifiers.None);

    /// <summary>The whole tree, before anything is dropped. Its labels are in Localisation/MenuLabels.resx.</summary>
    public static IReadOnlyList<MenuEntry> Tree { get; } =
    [
        MenuEntry.Command(CommandNames.ViewToggleShowUpcomingTracks, "PlayingTracks.ShowUpcoming"),
        MenuEntry.Separator,
        MenuEntry.Action(RemoveFromQueue),
        MenuEntry.Command(CommandNames.PlaybackToggleSkip, "PlayingTracks.Skip"),
        MenuEntry.Separator,
        MenuEntry.Action(StopAfter),
        MenuEntry.Separator,
        MenuEntry.Submenu("Menu.PlayingTracks.List",
            MenuEntry.Command(CommandNames.NowPlayingListClear, "PlayingTracks.Clear"),
            MenuEntry.Command(CommandNames.NowPlayingListClearBefore, "PlayingTracks.ClearBefore")),
        MenuEntry.Separator,
        MenuEntry.Action(Remove),
    ];

    /// <summary>
    /// The menu as it shows now (<see cref="MenuTree.Prune"/>), for what is selected. Skip Track is ticked
    /// when the first of the selected is on the <b>Skip list</b>, though each is toggled on its own. Stop After Track
    /// is ticked while it is set for any <b>Entry</b>, with that one's title under it.
    /// </summary>
    public static IReadOnlyList<MenuEntry> Build(
        Func<string, bool> isCommandVisible,
        Func<string, bool?> isCommandOn,
        Func<string, bool> isActionVisible,
        PlayingTracksSelection selection,
        IReadOnlyList<HotkeyBinding> hotkeys)
    {
        var isSet = selection.StopsAfter is not null;
        var menu = MenuTree.Prune(Tree, name => isCommandVisible(name) && (name != CommandNames.PlaybackToggleSkip || selection.Count > 0), isCommandOn, IsShown, _ => false, hotkeys);
        menu = MenuTree.With(menu, CommandNames.PlaybackToggleSkip, item => item with { IsToggle = true, IsChecked = selection.IsSkipped });
        menu = MenuTree.With(menu, StopAfter, item => item with { IsToggle = true, IsChecked = isSet, IsEnabled = isSet || selection.WillPlay });
        menu = MenuTree.With(menu, CommandNames.NowPlayingListClearBefore, item => item with { IsEnabled = selection.Count > 0 });
        menu = MenuTree.With(menu, Remove, item => item with { Hotkey = RemoveKey });
        return isSet ? [.. menu.SelectMany(item => item.Target == StopAfter ? [item, TitleOf(selection.StopsAfter!)] : new[] { item })] : menu;

        bool IsShown(string action) => isActionVisible(action) && action switch
        {
            RemoveFromQueue => selection.HasQueued,
            StopAfter => isSet || selection.Count == 1,
            Remove => selection.Count > 0,
            _ => true,
        };
    }

    private static MenuEntry TitleOf(string title) =>
        MenuEntry.Action("") with { Text = title.Length > TitleLength ? title[..(TitleLength - 1)] + "…" : title, IsEnabled = false };
}
