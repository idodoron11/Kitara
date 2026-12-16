using Avalonia.Controls;
using Avalonia.Input;
using Kitara.App.Localisation;

namespace Kitara.App.Commands;

/// <summary>The main menu model drawn as Avalonia menu items (the menu button's menu on Windows and Linux).</summary>
public static class MenuItems
{
    /// <summary>One menu item per entry; clicking a leaf runs it through <paramref name="run"/>.</summary>
    public static IReadOnlyList<Control> Build(IReadOnlyList<MenuEntry> entries, Func<MenuEntry, Task> run) =>
        [.. entries.Select(entry => Build(entry, run))];

    private static Control Build(MenuEntry entry, Func<MenuEntry, Task> run)
    {
        if (entry.Kind == MenuEntryKind.Separator) return new Separator();
        var item = new MenuItem { Header = entry.Label, InputGesture = entry.Hotkey?.ToKeyGesture(), IsEnabled = entry.IsEnabled };
        if (entry.Kind == MenuEntryKind.Submenu)
        {
            foreach (var child in Build(entry.Items, run)) item.Items.Add(child);
        }
        else
        {
            item.Click += (_, _) => _ = run(entry);
        }
        return item;
    }
}

/// <summary>
/// The main menu model as a macOS global menu bar: File, Edit and the rest beside the application
/// menu, each leaf with its key equivalent.
/// </summary>
public static class MacMainMenu
{
    /// <summary>
    /// Replaces the items of <paramref name="menu"/> with <paramref name="entries"/>. The native menu
    /// bar can update only the menu it was first given, so a window's menu is refilled, never replaced.
    /// </summary>
    public static void Fill(NativeMenu menu, IReadOnlyList<MenuEntry> entries, Func<MenuEntry, Task> run)
    {
        ArgumentNullException.ThrowIfNull(menu);
        menu.Items.Clear();
        foreach (var entry in entries) menu.Items.Add(Build(entry, run));
    }

    private static NativeMenu Build(IReadOnlyList<MenuEntry> entries, Func<MenuEntry, Task> run)
    {
        var menu = new NativeMenu();
        Fill(menu, entries, run);
        return menu;
    }

    private static NativeMenuItemBase Build(MenuEntry entry, Func<MenuEntry, Task> run)
    {
        if (entry.Kind == MenuEntryKind.Separator) return new NativeMenuItemSeparator();
        var item = new NativeMenuItem(entry.Label) { Gesture = entry.Hotkey?.ToKeyGesture(), IsEnabled = entry.IsEnabled };
        if (entry.Kind == MenuEntryKind.Submenu)
        {
            item.Menu = Build(entry.Items, run);
        }
        else
        {
            item.Click += (_, _) => _ = run(entry);
        }
        return item;
    }
}

/// <summary>
/// The items Kitara adds to the macOS application menu: Preferences… (Cmd+Comma) once its
/// <b>Command</b> has a handler. macOS's own Hide and Quit (Cmd+Q) follow them; there is no About
/// item yet.
/// </summary>
public static class MacApplicationMenu
{
    public static NativeMenu Build(CommandDispatcher commands)
    {
        var menu = new NativeMenu();
        if (commands.IsVisible("EditPreferences"))
        {
            var preferences = new NativeMenuItem(MenuLabels.MacApp_Preferences) { Gesture = new KeyGesture(Key.OemComma, KeyModifiers.Meta) };
            preferences.Click += (_, _) => _ = commands.RunAsync("EditPreferences");
            menu.Items.Add(preferences);
        }
        return menu;
    }
}
