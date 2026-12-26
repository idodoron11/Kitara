using Kitara.App.Theme;

namespace Kitara.App.Commands;

/// <summary>
/// The <b>Quick menu</b> the <b>Menu button</b> opens: Arrange Panels, Edit Preferences, the
/// <b>Theme</b> list, the other player modes and the Now Playing Assistant, in the reference build's
/// order. Like the <b>Main menu</b>, it shows only what works now: an item whose <b>Command</b> or
/// action has no handler waits for its feature.
/// </summary>
public static class QuickMenu
{
    /// <summary>
    /// The Theme ▸ items, one per <b>Theme mode</b> in the enum's order. Each is a choice whose
    /// action is "Theme." and the mode's name, and whose label has that key in MenuLabels.resx.
    /// </summary>
    public static IReadOnlyList<ThemeMode> ThemeModes { get; } = Enum.GetValues<ThemeMode>();

    /// <summary>The Theme ▸ action that sets <paramref name="mode"/>.</summary>
    public static string ThemeAction(ThemeMode mode) => "Theme." + mode;

    /// <summary>The whole tree, before anything is dropped. Its labels are in Localisation/MenuLabels.resx.</summary>
    public static IReadOnlyList<MenuEntry> Tree { get; } =
    [
        MenuEntry.Action("View.ArrangePanels"),
        MenuEntry.Command(CommandNames.EditPreferences),
        MenuEntry.Submenu("Quick.Theme", [.. ThemeModes.Select(mode => MenuEntry.Choice(ThemeAction(mode)))]),
        MenuEntry.Separator,
        MenuEntry.Command(CommandNames.ViewToggleMiniPlayer, "Quick.ViewToggleMiniPlayer"),
        MenuEntry.Command(CommandNames.ViewToggleMicroPlayer, "Quick.ViewToggleMicroPlayer"),
        MenuEntry.Separator,
        MenuEntry.Command(CommandNames.ViewJumpList, "Quick.ViewJumpList"),
    ];

    /// <summary>
    /// The <b>Quick menu</b> as it shows now, the choice for <paramref name="modeInEffect"/> ticked;
    /// see <see cref="MenuTree.Prune"/>.
    /// </summary>
    public static IReadOnlyList<MenuEntry> Build(
        Func<string, bool> isCommandVisible,
        Func<string, bool?> isCommandOn,
        Func<string, bool> isActionVisible,
        ThemeMode? modeInEffect,
        IReadOnlyList<HotkeyBinding> hotkeys) =>
        MenuTree.Prune(
            Tree, isCommandVisible, isCommandOn, isActionVisible,
            action => modeInEffect is { } mode && action == ThemeAction(mode),
            hotkeys);
}
