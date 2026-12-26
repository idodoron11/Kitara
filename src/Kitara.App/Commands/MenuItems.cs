using Avalonia.Controls;

namespace Kitara.App.Commands;

/// <summary>A menu model drawn as Avalonia menu items: the <b>Main menu</b> and the <b>Quick menu</b> on Windows and Linux, and the track list's context menu.</summary>
public static class MenuItems
{
    /// <summary>One menu item per entry; clicking a leaf runs it through <paramref name="run"/>.</summary>
    public static IReadOnlyList<Control> Build(IReadOnlyList<MenuEntry> entries, Func<MenuEntry, Task> run) =>
        MenuEntry.Map<Control>(
            entries,
            separator: () => new Separator(),
            submenu: (entry, children) =>
            {
                var item = Item(entry);
                foreach (var child in children) item.Items.Add(child);
                return item;
            },
            leaf: entry =>
            {
                var item = Item(entry);
                item.Click += (_, _) => _ = run(entry);
                return item;
            });

    private static MenuItem Item(MenuEntry entry) => new()
    {
        Header = entry.Text is { } text ? text.Replace("_", "__", StringComparison.Ordinal) : entry.Label, // a single one marks an access key
        InputGesture = entry.Hotkey?.ToKeyGesture(),
        ToggleType = entry.ToggleType,
        GroupName = entry.Group,
        IsChecked = entry.IsChecked,
        IsEnabled = entry.IsEnabled,
    };
}
