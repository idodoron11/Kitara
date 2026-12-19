namespace Kitara.App.Commands;

/// <summary>
/// The <b>Quick menu</b> the <b>Menu button</b> opens: Arrange Panels, Edit Preferences, the
/// <b>Theme</b> list, the other player modes and the Now Playing Assistant, in the reference build's
/// order. Like the <b>Main menu</b>, it shows only what works now: an item whose <b>Command</b> or
/// action has no handler waits for its feature.
/// </summary>
public static class QuickMenu
{
    /// <summary>Theme ▸ Kitara Light: sets the <b>Theme mode</b> to Kitara Light.</summary>
    public const string ThemeKitaraLight = "Theme.KitaraLight";

    /// <summary>Theme ▸ Kitara Dark: sets the <b>Theme mode</b> to Kitara Dark.</summary>
    public const string ThemeKitaraDark = "Theme.KitaraDark";

    /// <summary>Theme ▸ Follow system: sets the <b>Theme mode</b> to Follow system.</summary>
    public const string ThemeFollowSystem = "Theme.FollowSystem";

    /// <summary>The whole tree, before anything is dropped. Its labels are in Localisation/MenuLabels.resx.</summary>
    public static IReadOnlyList<MenuEntry> Tree { get; } =
    [
        MenuEntry.Action("View.ArrangePanels"),
        MenuEntry.Command(CommandNames.EditPreferences),
        MenuEntry.Submenu("Quick.Theme",
            MenuEntry.Choice(ThemeKitaraLight),
            MenuEntry.Choice(ThemeKitaraDark),
            MenuEntry.Choice(ThemeFollowSystem)),
        MenuEntry.Separator,
        MenuEntry.Command("ViewToggleMiniPlayer", "Quick.ViewToggleMiniPlayer"),
        MenuEntry.Command("ViewToggleMicroPlayer", "Quick.ViewToggleMicroPlayer"),
        MenuEntry.Separator,
        MenuEntry.Command("ViewJumpList", "Quick.ViewJumpList"),
    ];

    /// <summary>The <b>Quick menu</b> as it shows now, the <b>Theme mode</b> in effect ticked; see <see cref="MenuShown.Of"/>.</summary>
    public static IReadOnlyList<MenuEntry> Build(
        Func<string, bool> isCommandVisible,
        Func<string, bool> isActionVisible,
        Func<string, bool> isActionChecked,
        IReadOnlyList<HotkeyBinding> hotkeys) =>
        MenuShown.Of(Tree, isCommandVisible, isActionVisible, isActionChecked, hotkeys);
}
