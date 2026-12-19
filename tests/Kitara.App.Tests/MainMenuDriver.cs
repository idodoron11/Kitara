using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Kitara.App.Tests;

/// <summary>Drives the <b>Main menu</b> as a user does on Windows and Linux: the <b>Title button</b>, then an item.</summary>
public static class MainMenuDriver
{
    /// <summary>Opens the menu with the <b>Title button</b> and clicks the item at <paramref name="path"/> ("File", "Exit").</summary>
    public static void Click(Window window, params string[] path)
    {
        Find(window, path).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Opens the menu with the <b>Title button</b> and returns the item at <paramref name="path"/>, without clicking it.</summary>
    public static MenuItem Find(Window window, params string[] path)
    {
        var button = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "TitleButton");
        var centre = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
        window.MouseDown(centre, MouseButton.Left);
        window.MouseUp(centre, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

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
