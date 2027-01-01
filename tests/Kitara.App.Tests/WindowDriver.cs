using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.App.Commands;
using Kitara.App.Features.Preferences;
using Kitara.Platform;

namespace Kitara.App.Tests;

/// <summary>
/// Drives any window as a user does: finds a control by its name, clicks and presses keys. Each action
/// also runs the UI thread's queued work. Imported statically by every App test.
/// </summary>
public static class WindowDriver
{
    /// <summary>The modifier of most <b>Hotkeys</b> on the running OS: Cmd on macOS, Ctrl elsewhere.</summary>
    public static RawInputModifiers Command => Host.Os == HostOs.MacOS ? RawInputModifiers.Meta : RawInputModifiers.Control;

    /// <summary>The one control of type <typeparamref name="T"/> named <paramref name="name"/> under <paramref name="root"/>.</summary>
    public static T Part<T>(Visual root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    /// <summary>The middle of <paramref name="control"/> in window coordinates.</summary>
    public static Point CentreOf(Window window, Control control) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    /// <summary>Clicks the middle of <paramref name="control"/> with the mouse.</summary>
    public static void Click(Window window, Control control, MouseButton button = MouseButton.Left) =>
        Click(window, CentreOf(window, control), button);

    public static void Click(Window window, Point point, MouseButton button = MouseButton.Left, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.MouseDown(point, button, modifiers);
        window.MouseUp(point, button, modifiers);
        Dispatcher.UIThread.RunJobs();
    }

    public static void DoubleClick(Window window, Point point)
    {
        Click(window, point);
        Click(window, point);
    }

    /// <summary>Runs what a click on <paramref name="button"/> does, wherever it is: it may be scrolled out of view.</summary>
    public static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Runs what a click on <paramref name="item"/> does, whether or not its menu is open.</summary>
    public static void Click(MenuItem item)
    {
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Opens the Preferences dialog over <paramref name="window"/> with its <b>Command</b>.</summary>
    public static PreferencesWindow OpenPreferences(MainWindow window)
    {
        _ = window.Commands.RunAsync(CommandNames.EditPreferences);
        Dispatcher.UIThread.RunJobs();
        return window.OwnedWindows.OfType<PreferencesWindow>().Single();
    }

    /// <summary>Clicks <b>Save</b> in the Preferences dialog.</summary>
    public static void Save(PreferencesWindow preferences) => Click(Part<Button>(preferences, "SaveButton"));

    /// <summary>Presses and releases a key.</summary>
    public static void Press(Window window, Key key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, PhysicalKey.None, null);
        try
        {
            if (window.IsVisible) window.KeyRelease(key, modifiers, PhysicalKey.None, null); // a key that closed it has no key-up
        }
        catch (ObjectDisposedException) when (!window.IsVisible)
        {
            // What the key started on another thread closed it just now: the release runs the waiting jobs first.
        }

        Dispatcher.UIThread.RunJobs();
    }
}
