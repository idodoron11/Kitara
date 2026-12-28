using System.Text.Json.Serialization;
using Avalonia.Input;
using Kitara.Platform;
using Kitara.Settings;

namespace Kitara.App.Commands;

/// <summary>The <b>Preferences</b> that hold the user's <b>Hotkeys</b>, on the Hotkeys tab.</summary>
public static class HotkeySettings
{
    /// <summary>
    /// The user's changes to the OS's default keys, by <b>Command</b> name (see <see cref="HotkeyTable"/>).
    /// <b>Default</b>: none, so the default keys apply.
    /// </summary>
    public static readonly Setting<IReadOnlyList<StoredHotkey>> Keys =
        Setting.Preference<IReadOnlyList<StoredHotkey>>("hotkeys.keys", [], HotkeysJson.Default.IReadOnlyListStoredHotkey, PreferencesTab.Hotkeys);

    /// <summary>The <b>Command</b> the mouse's first side button (back) runs; empty for none. <b>Default</b>: previous track.</summary>
    public static readonly Setting<string> MouseXButton1 =
        Setting.Preference("hotkeys.mouse.xButton1", DefaultMouseCommand(MouseButton.XButton1), HotkeysJson.Default.String, PreferencesTab.Hotkeys);

    /// <summary>The <b>Command</b> the mouse's second side button (forward) runs; empty for none. <b>Default</b>: next track.</summary>
    public static readonly Setting<string> MouseXButton2 =
        Setting.Preference("hotkeys.mouse.xButton2", DefaultMouseCommand(MouseButton.XButton2), HotkeysJson.Default.String, PreferencesTab.Hotkeys);

    /// <summary>The settings that together say which <b>Hotkeys</b> are in effect; see <see cref="InEffect"/>.</summary>
    public static readonly IReadOnlyList<Setting> All = [Keys, MouseXButton1, MouseXButton2];

    /// <summary>Every <b>Hotkey</b> in effect on <paramref name="os"/> with the stored settings: the keys, then the mouse side buttons.</summary>
    public static IReadOnlyList<HotkeyBinding> InEffect(HostOs os, ISettingsStore settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var bindings = HotkeyTable.Read(os, settings.Get(Keys)).Bindings.ToList();
        foreach (var (button, setting) in new[] { (MouseButton.XButton1, MouseXButton1), (MouseButton.XButton2, MouseXButton2) })
        {
            if (settings.Get(setting) is { Length: > 0 } command) bindings.Add(new HotkeyBinding(Hotkey.OfMouse(button), command, IsGlobal: false));
        }
        return bindings;
    }

    // The default side-button commands are the same on every OS.
    private static string DefaultMouseCommand(MouseButton button) =>
        DefaultHotkeys.For(HostOs.Windows).Single(b => b.Hotkey == Hotkey.OfMouse(button)).Command;
}

/// <summary>The source-generated serialisers of the <b>Hotkey</b> settings (no reflection).</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(IReadOnlyList<StoredHotkey>))]
[JsonSerializable(typeof(string))]
internal sealed partial class HotkeysJson : JsonSerializerContext;
