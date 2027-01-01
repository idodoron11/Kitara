using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Kitara.App.Commands;
using Kitara.App.Features.Equaliser;
using Kitara.Platform;

namespace Kitara.App;

// The dialogs over the main window, which are Kitara windows too: Hotkeys and the macOS global menu.
public sealed partial class MainWindow
{
    // Which main window each dialog belongs to, so a dialog is adopted once.
    private static readonly ConditionalWeakTable<Window, MainWindow> Dialogs = [];

    static MainWindow()
    {
        // A window gets its owner just before it shows, so its menu is in place from the start.
        WindowBase.OwnerProperty.Changed.AddClassHandler<Window>(OnOwnerChanged);
    }

    /// <summary>
    /// A window shown over a main window, or over one of its dialogs (a message over Preferences),
    /// is a Kitara window too: the main window adopts it.
    /// </summary>
    private static void OnOwnerChanged(Window window, AvaloniaPropertyChangedEventArgs change)
    {
        if (window is MainWindow || Dialogs.TryGetValue(window, out _)) return;
        for (var owner = change.NewValue as WindowBase; owner is not null; owner = owner.Owner)
        {
            if (owner is not MainWindow main) continue;
            Dialogs.Add(window, main);
            main.Adopt(window);
            return;
        }
    }

    /// <summary>
    /// Makes a dialog behave as a Kitara window: while it is active, the <b>Hotkeys</b> run this
    /// window's <b>Commands</b>, and on macOS it shows this window's global menu, the same menu
    /// instance, which the refills keep up to date.
    /// </summary>
    private void Adopt(Window dialog)
    {
        LocalHotkeys.AttachToDialog(dialog, Commands, Hotkeys, () => HostOs, combinationsFirst: dialog is EqualiserWindow);
        if (_hostOs == HostOs.MacOS && _macMenu is not null) NativeMenu.SetMenu(dialog, _macMenu);
    }
}
