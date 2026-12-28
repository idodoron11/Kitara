using Avalonia.Controls;

namespace Kitara.App.Tests;

/// <summary>Drives the <b>Main menu</b> as a user does on Windows and Linux: the <b>Title button</b>, then an item.</summary>
public static class MainMenuDriver
{
    /// <summary>Opens the menu with the <b>Title button</b> and clicks the item at <paramref name="path"/> ("File", "Exit").</summary>
    public static void Click(Window window, params string[] path) => WindowDriver.Click(Find(window, path));

    /// <summary>Opens the menu with the <b>Title button</b> and returns the item at <paramref name="path"/>, without clicking it.</summary>
    public static MenuItem Find(Window window, params string[] path)
    {
        var button = Part<Button>(window, "TitleButton");
        WindowDriver.Click(window, button);

        IEnumerable<object?> items = ((MenuFlyout)button.Flyout!).Items;
        MenuItem? item = null;
        foreach (var header in path)
        {
            item = items.OfType<MenuItem>().SingleOrDefault(i => (string?)i.Header == header)
                ?? throw new InvalidOperationException($"The menu has no item '{header}' (path {string.Join(" > ", path)}).");
            items = item.Items;
        }
        return item!;
    }
}
