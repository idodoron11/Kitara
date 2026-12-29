using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Kitara.Platform;

namespace Kitara.App.Commands;

/// <summary>
/// Local <b>Hotkeys</b> on a Kitara window: while the window is active, a key bound to a
/// <b>Command</b> with a handler runs it. A focused text box keeps the copy, cut, paste and
/// select-all keys and every key that types a character, so typing and copy-paste work. A mouse side button bound to a <b>Command</b>
/// with a handler runs it when pressed over the window.
/// </summary>
public static class LocalHotkeys
{
    /// <summary>
    /// Starts handling the main window's keys with the bindings <paramref name="bindings"/> gives at
    /// each press. A hotkey runs before the focused control sees the key, even when a button has focus.
    /// </summary>
    public static void Attach(Window window, CommandDispatcher commands, Func<IReadOnlyList<HotkeyBinding>> bindings, Func<HostOs> os)
    {
        // Tunnel, so the hotkey runs before a focused control acts on the key.
        window.AddHandler(InputElement.KeyDownEvent, (_, e) => OnKeyDown(window, e, commands, bindings, os), RoutingStrategies.Tunnel);
        AttachMouse(window, commands, bindings);
    }

    /// <summary>
    /// Has the keys and mouse side buttons pressed in <paramref name="content"/>, shown in a pop-up over the
    /// main window, run its hotkeys as <see cref="Attach"/> does: a flyout passes neither on to its window.
    /// </summary>
    public static void AttachToPopup(Control content, Window window, CommandDispatcher commands, Func<IReadOnlyList<HotkeyBinding>> bindings, Func<HostOs> os)
    {
        content.AddHandler(InputElement.KeyDownEvent, (_, e) => OnKeyDown(window, e, commands, bindings, os), RoutingStrategies.Tunnel);
        AttachMouse(content, commands, bindings);
    }

    /// <summary>
    /// Starts handling a dialog's keys with the main window's <b>Commands</b> and bindings. The
    /// dialog's own controls come first: a key runs its <b>Command</b> only when no control took it
    /// (the Hotkeys capture box takes every key), and Enter and Escape always press the dialog's
    /// default and cancel buttons.
    /// </summary>
    /// <param name="combinationsFirst">
    /// For a window that stays open beside the main window: a key pressed with Ctrl, Alt or Cmd runs its <b>Command</b>
    /// before a control sees it, unless a text box has the focus. The keys that lists and sliders need have none of those.
    /// </param>
    public static void AttachToDialog(Window dialog, CommandDispatcher commands, Func<IReadOnlyList<HotkeyBinding>> bindings, Func<HostOs> os, bool combinationsFirst = false)
    {
        if (combinationsFirst)
        {
            dialog.AddHandler(InputElement.KeyDownEvent, (_, e) =>
            {
                if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) == 0 || e.Source is TextBox) return;
                OnKeyDown(dialog, e, commands, bindings, os);
            }, RoutingStrategies.Tunnel);
        }

        // Bubble, so the focused control acts on the key first.
        dialog.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.KeyModifiers == KeyModifiers.None && e.Key is Key.Enter or Key.Escape) return;
            OnKeyDown(dialog, e, commands, bindings, os);
        }, RoutingStrategies.Bubble);
        AttachMouse(dialog, commands, bindings);
    }

    private static void OnKeyDown(Window window, KeyEventArgs e, CommandDispatcher commands, Func<IReadOnlyList<HotkeyBinding>> bindings, Func<HostOs> os)
    {
        if (e.Handled || !window.IsActive) return;
        var pressed = new Hotkey(e.Key, e.KeyModifiers);
        if (window.FocusManager?.GetFocusedElement() is TextBox && (IsTextEditingKey(pressed, os()) || TypesCharacter(e, os()))) return;
        var binding = bindings().FirstOrDefault(b => b.Hotkey == pressed && commands.IsVisible(b.Command));
        if (binding is null) return;
        e.Handled = true;
        _ = commands.RunAsync(binding.Command);
    }

    private static void AttachMouse(Control target, CommandDispatcher commands, Func<IReadOnlyList<HotkeyBinding>> bindings)
    {
        target.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            var button = e.GetCurrentPoint(target).Properties.PointerUpdateKind switch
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

    /// <summary>
    /// Whether the key types a character. AltGr types some, and Windows reports it as Ctrl and Alt together: then the
    /// symbol is what the keyboard layout makes of the key with both, also the accent of a dead key, and there is none
    /// where they type nothing. On macOS nearly every such key types something with Option.
    /// </summary>
    private static bool TypesCharacter(KeyEventArgs e, HostOs os)
    {
        var modifiers = e.KeyModifiers & ~KeyModifiers.Shift;
        if (os == HostOs.Windows && modifiers == (KeyModifiers.Control | KeyModifiers.Alt)) return e.KeySymbol is { Length: > 0 } symbol && !char.IsControl(symbol[0]);
        var isCharacterKey = e.Key is Key.Space
            or (>= Key.D0 and <= Key.D9) or (>= Key.A and <= Key.Z)
            or (>= Key.NumPad0 and <= Key.Divide)
            or (>= Key.OemSemicolon and <= Key.OemBackslash);
        return isCharacterKey && (modifiers == KeyModifiers.None || (os == HostOs.MacOS && modifiers == KeyModifiers.Alt));
    }
}
