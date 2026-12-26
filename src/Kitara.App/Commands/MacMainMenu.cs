using Avalonia.Controls;

namespace Kitara.App.Commands;

/// <summary>
/// The main menu model as a macOS global menu bar: File, Edit and the rest beside the application
/// menu, each leaf with its key equivalent and check mark.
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
        foreach (var item in Build(entries, run)) menu.Items.Add(item);
    }

    private static IReadOnlyList<NativeMenuItemBase> Build(IReadOnlyList<MenuEntry> entries, Func<MenuEntry, Task> run) =>
        MenuEntry.Map<NativeMenuItemBase>(
            entries,
            separator: () => new NativeMenuItemSeparator(),
            submenu: (entry, children) =>
            {
                var submenu = new NativeMenu();
                foreach (var child in children) submenu.Items.Add(child);
                return new NativeMenuItem(entry.Label) { Menu = submenu };
            },
            leaf: entry =>
            {
                var item = new NativeMenuItem(entry.Label)
                {
                    Gesture = entry.Hotkey?.ToKeyGesture(),
                    ToggleType = entry.ToggleType,
                    IsChecked = entry.IsChecked,
                    IsEnabled = entry.IsEnabled,
                };
                item.Click += (_, _) => _ = run(entry);
                return item;
            });
}
