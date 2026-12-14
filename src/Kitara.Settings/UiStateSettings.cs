using System.Text.Json.Serialization;

namespace Kitara.Settings;

/// <summary>A window's size in device-independent pixels.</summary>
public sealed record WindowSize(double Width, double Height);

/// <summary>A window's top-left corner in screen pixels, as the OS places windows.</summary>
public sealed record WindowPosition(int X, int Y);

/// <summary>The <b>UI state</b> Kitara remembers: what its windows looked like when they were last closed.</summary>
public static class UiStateSettings
{
    /// <summary>
    /// The main window's size. <b>Default</b>: 1400 × 832, the factory main window's size.
    /// </summary>
    public static readonly Setting<WindowSize> MainWindowSize =
        Setting.UiState("window.main.size", new WindowSize(1400, 832), SettingsJson.Default.WindowSize);

    /// <summary>
    /// Where the Preferences dialog was when it last closed. <b>Default</b>: none, so it opens
    /// centred on the main window.
    /// </summary>
    public static readonly Setting<WindowPosition?> PreferencesWindowPosition =
        Setting.UiState<WindowPosition?>("window.preferences.position", null, SettingsJson.Default.WindowPosition);
}

/// <summary>The source-generated serialisers of the values Kitara's settings hold (no reflection).</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(WindowSize))]
[JsonSerializable(typeof(WindowPosition))]
internal sealed partial class SettingsJson : JsonSerializerContext;
