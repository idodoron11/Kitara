namespace Kitara.App.Commands;

/// <summary>The Playing Tracks <b>Panel</b>'s context menu. Like the <b>Main menu</b>, it shows only what works now.</summary>
public static class PlayingTracksMenu
{
    /// <summary>The whole tree, before anything is dropped. Its labels are in Localisation/MenuLabels.resx.</summary>
    public static IReadOnlyList<MenuEntry> Tree { get; } =
    [
        MenuEntry.Command(CommandNames.ViewToggleShowUpcomingTracks, "PlayingTracks.ShowUpcoming"),
    ];

    /// <summary>The menu as it shows now; see <see cref="MenuTree.Prune"/>.</summary>
    public static IReadOnlyList<MenuEntry> Build(
        Func<string, bool> isCommandVisible,
        Func<string, bool?> isCommandOn,
        Func<string, bool> isActionVisible,
        IReadOnlyList<HotkeyBinding> hotkeys) =>
        MenuTree.Prune(Tree, isCommandVisible, isCommandOn, isActionVisible, _ => false, hotkeys);
}
