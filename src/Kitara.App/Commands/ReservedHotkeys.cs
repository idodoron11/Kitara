using Avalonia.Input;
using Kitara.Platform;

namespace Kitara.App.Commands;

/// <summary>
/// The keys that can never be a <b>Hotkey</b>, because the OS or text editing needs them: Caps
/// Lock, Num Lock and Escape; copy, cut, paste and Ctrl+Delete (with Cmd on macOS); and on macOS
/// also quit, hide, settings and close window. The Hotkeys tab refuses them, and an OS's
/// <b>Default</b> table leaves out a key reserved there.
/// </summary>
public static class ReservedHotkeys
{
    private static readonly Key[] AlwaysReserved = [Key.CapsLock, Key.NumLock, Key.Escape];

    // Copy, cut and paste, and Ctrl+Delete, which text editing needs; with Cmd on macOS.
    private static readonly Key[] ReservedWithCommandKey = [Key.C, Key.X, Key.V, Key.Delete];

    // macOS's own: quit, hide, settings and close window.
    private static readonly Key[] MacReservedWithCmd = [Key.Q, Key.H, Key.OemComma, Key.W];

    /// <summary>Whether <paramref name="key"/> is reserved on <paramref name="os"/>, so it can never be a <b>Hotkey</b>.</summary>
    public static bool Contains(Hotkey key, HostOs os)
    {
        if (AlwaysReserved.Contains(key.Key)) return true;
        var commandKey = os == HostOs.MacOS ? KeyModifiers.Meta : KeyModifiers.Control;
        if (key.Modifiers == commandKey && ReservedWithCommandKey.Contains(key.Key)) return true;
        return os == HostOs.MacOS && key.Modifiers == KeyModifiers.Meta && MacReservedWithCmd.Contains(key.Key);
    }
}
