using Avalonia.Input;
using Kitara.Platform;

namespace Kitara.App.Commands;

/// <summary>
/// A <b>Hotkey</b> gesture: a key with modifiers, or a mouse side button. Its text form is readable
/// and the same on every OS ("Ctrl+P", "Cmd+P", "Alt+NumPadMinus", "MouseXButton1"); Cmd is the
/// macOS Command key.
/// </summary>
public readonly record struct Hotkey(Key Key, KeyModifiers Modifiers, MouseButton Mouse = MouseButton.None)
{
    private static readonly (KeyModifiers Modifier, string Name)[] ModifierNames =
    [
        (KeyModifiers.Control, "Ctrl"),
        (KeyModifiers.Meta, "Cmd"),
        (KeyModifiers.Alt, "Alt"),
        (KeyModifiers.Shift, "Shift"),
    ];

    private static readonly (Key Key, string Name)[] KeyNames =
    [
        (Key.Enter, "Enter"),
        (Key.CapsLock, "CapsLock"),
        (Key.PageUp, "PageUp"),
        (Key.PageDown, "PageDown"),
        (Key.OemMinus, "Minus"),
        (Key.OemComma, "Comma"),
        (Key.Subtract, "NumPadMinus"),
        (Key.Add, "NumPadPlus"),
        (Key.D0, "0"), (Key.D1, "1"), (Key.D2, "2"), (Key.D3, "3"), (Key.D4, "4"),
        (Key.D5, "5"), (Key.D6, "6"), (Key.D7, "7"), (Key.D8, "8"), (Key.D9, "9"),
    ];

    private static readonly (MouseButton Button, string Name)[] MouseNames =
    [
        (MouseButton.XButton1, "MouseXButton1"),
        (MouseButton.XButton2, "MouseXButton2"),
    ];

    /// <summary>A mouse side button.</summary>
    public static Hotkey OfMouse(MouseButton button) => new(Key.None, KeyModifiers.None, button);

    /// <summary>Reads the text form; throws <see cref="FormatException"/> for text that names no gesture.</summary>
    public static Hotkey Parse(string text)
    {
        foreach (var (button, name) in MouseNames)
        {
            if (text == name) return OfMouse(button);
        }

        var parts = text.Split('+');
        var modifiers = KeyModifiers.None;
        foreach (var part in parts[..^1])
        {
            var match = ModifierNames.Where(m => m.Name == part).Select(m => (KeyModifiers?)m.Modifier).SingleOrDefault()
                ?? throw new FormatException($"'{part}' in '{text}' is not a modifier.");
            modifiers |= match;
        }

        var keyName = parts[^1];
        var named = KeyNames.Where(k => k.Name == keyName).Select(k => (Key?)k.Key).SingleOrDefault();
        if (named is { } key || Enum.TryParse(keyName, ignoreCase: false, out key) && !int.TryParse(keyName, out _))
        {
            return new Hotkey(key, modifiers);
        }
        throw new FormatException($"'{keyName}' in '{text}' is not a key.");
    }

    /// <summary>The gesture a menu shows beside an item (each OS draws its own symbols); null for a mouse button.</summary>
    public KeyGesture? ToKeyGesture() => Mouse == MouseButton.None ? new KeyGesture(Key, Modifiers) : null;

    // macOS draws modifiers as symbols, in its own order, with no separator ("⌥⇧⌘P").
    private static readonly (KeyModifiers Modifier, string Symbol)[] MacSymbols =
    [
        (KeyModifiers.Control, "⌃"),
        (KeyModifiers.Alt, "⌥"),
        (KeyModifiers.Shift, "⇧"),
        (KeyModifiers.Meta, "⌘"),
    ];

    private static readonly (string Name, string MacName)[] MacKeyNames =
    [
        ("Comma", ","),
        ("Minus", "-"),
    ];

    /// <summary>
    /// The gesture as the Hotkeys list shows it on <paramref name="os"/>: the text form on Windows and
    /// Linux ("Ctrl+Shift+P"); on macOS the modifier symbols before the key ("⇧⌘P").
    /// </summary>
    public string ToDisplayString(HostOs os)
    {
        var text = ToString();
        if (os != HostOs.MacOS || Mouse != MouseButton.None) return text;
        var keyName = text[(text.LastIndexOf('+') + 1)..];
        keyName = MacKeyNames.Where(k => k.Name == keyName).Select(k => k.MacName).FirstOrDefault() ?? keyName;
        return ModifierSymbols(Modifiers) + keyName;
    }

    /// <summary>
    /// Modifiers alone, as a capture shows them while only they are held: "Ctrl+Shift+" on Windows
    /// and Linux, "⇧⌘" on macOS.
    /// </summary>
    public static string ModifiersDisplayString(KeyModifiers modifiers, HostOs os) =>
        os == HostOs.MacOS
            ? ModifierSymbols(modifiers)
            : string.Concat(ModifierNames.Where(m => modifiers.HasFlag(m.Modifier)).Select(m => m.Name + "+"));

    private static string ModifierSymbols(KeyModifiers modifiers) =>
        string.Concat(MacSymbols.Where(m => modifiers.HasFlag(m.Modifier)).Select(m => m.Symbol));

    public override string ToString()
    {
        var mouse = Mouse;
        if (mouse != MouseButton.None) return MouseNames.Single(m => m.Button == mouse).Name;
        var key = Key;
        var keyName = KeyNames.Where(k => k.Key == key).Select(k => k.Name).FirstOrDefault() ?? Key.ToString();
        var modifiers = Modifiers;
        return string.Join('+', ModifierNames.Where(m => modifiers.HasFlag(m.Modifier)).Select(m => m.Name).Append(keyName));
    }
}

/// <summary>A <b>Hotkey</b> bound to a <b>Command</b> by name, and whether it works while Kitara is in the background.</summary>
public sealed record HotkeyBinding(Hotkey Hotkey, string Command, bool IsGlobal);
