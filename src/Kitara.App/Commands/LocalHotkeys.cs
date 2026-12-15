using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Kitara.Platform;

namespace Kitara.App.Commands;

/// <summary>
/// Local <b>Hotkeys</b> on a Kitara window: while the window is active, a key bound to a
/// <b>Command</b> with a handler runs it, even when a button has focus. A focused text box keeps the
/// copy, cut, paste and select-all keys, so typing and copy-paste work. A mouse side button bound
/// to a <b>Command</b> with a handler runs it when pressed over the window.
/// </summary>
public static class LocalHotkeys
{
    /// <summary>Starts handling the window's keys with the bindings <paramref name="bindings"/> gives at each press.</summary>
    public static void Attach(Window window, CommandDispatcher commands, Func<IReadOnlyList<HotkeyBinding>> bindings, Func<HostOs> os)
    {
        // Tunnel, so the hotkey runs before a focused control acts on the key.
        window.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Handled || !window.IsActive) return;
            var pressed = new Hotkey(e.Key, e.KeyModifiers);
            if (window.FocusManager?.GetFocusedElement() is TextBox && IsTextEditingKey(pressed, os())) return;
            var binding = bindings().FirstOrDefault(b => b.Hotkey == pressed && commands.IsVisible(b.Command));
            if (binding is null) return;
            e.Handled = true;
            _ = commands.RunAsync(binding.Command);
        }, RoutingStrategies.Tunnel);

        window.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            var button = e.GetCurrentPoint(window).Properties.PointerUpdateKind switch
            {
                PointerUpdateKind.XButton1Pressed => MouseButton.XButton1,
                PointerUpdateKind.XButton2Pressed => MouseButton.XButton2,
                _ => MouseButton.None,
            };
            if (button == MouseButton.None) return;
            var binding = bindings().FirstOrDefault(b => b.Hotkey == Hotkey.OfMouse(button) && commands.IsVisible(b.Command));
            if (binding is null) return;
            e.Handled = true;
            _ = commands.RunAsync(binding.Command);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private static bool IsTextEditingKey(Hotkey hotkey, HostOs os) =>
        hotkey.Modifiers == (os == HostOs.MacOS ? KeyModifiers.Meta : KeyModifiers.Control)
        && hotkey.Key is Key.C or Key.X or Key.V or Key.A;
}
