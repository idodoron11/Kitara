using System.Text.Json.Serialization;

namespace Kitara.Settings;

/// <summary>A window's size in device-independent pixels.</summary>
public sealed record WindowSize(double Width, double Height);

/// <summary>A window's top-left corner in screen pixels, as the OS places windows.</summary>
public sealed record WindowPosition(int X, int Y);

/// <summary>The <b>UI state</b> Kitara remembers: what its windows and panels looked like when they were last used.</summary>
public static class UiStateSettings
{
    /// <summary>
    /// The main window's size. <b>Default</b>: 1400 × 832, the reference build's main window size.
    /// </summary>
    public static readonly Setting<WindowSize> MainWindowSize =
        Setting.UiState("window.main.size", new WindowSize(1400, 832), SettingsJson.Default.WindowSize);

    /// <summary>
    /// Where the main window was when it was last closed, or before it was maximised. <b>Default</b>:
    /// none, so it opens centred on the primary screen.
    /// </summary>
    public static readonly Setting<WindowPosition?> MainWindowPosition =
        Setting.UiState<WindowPosition?>("window.main.position", null, SettingsJson.Default.WindowPosition);

    /// <summary>Whether the main window was maximised when it was last closed. <b>Default</b>: no.</summary>
    public static readonly Setting<bool> MainWindowMaximised =
        Setting.UiState("window.main.maximised", false, SettingsJson.Default.Boolean);

    /// <summary>
    /// Where the Preferences dialog was when it last closed. <b>Default</b>: none, so it opens
    /// centred on the main window.
    /// </summary>
    public static readonly Setting<WindowPosition?> PreferencesWindowPosition =
        Setting.UiState<WindowPosition?>("window.preferences.position", null, SettingsJson.Default.WindowPosition);

    /// <summary>
    /// Where the header bar's button editor was when it last closed. <b>Default</b>: none, so it
    /// opens centred on the main window.
    /// </summary>
    public static readonly Setting<WindowPosition?> ToolbarEditorWindowPosition =
        Setting.UiState<WindowPosition?>("window.toolbarEditor.position", null, SettingsJson.Default.WindowPosition);

    /// <summary>
    /// Where the equaliser window was when it last closed. <b>Default</b>: none, so it opens
    /// centred on the main window.
    /// </summary>
    public static readonly Setting<WindowPosition?> EqualiserWindowPosition =
        Setting.UiState<WindowPosition?>("window.equaliser.position", null, SettingsJson.Default.WindowPosition);

    /// <summary>The width of the Playing Tracks panel, in device-independent pixels. <b>Default</b>: 250.</summary>
    public static readonly Setting<double> PlayingTracksWidth =
        Setting.UiState("panel.playingTracks.width", 250.0, SettingsJson.Default.Double);

    /// <summary>Whether the Playing Tracks panel shows only what plays now and next. <b>Default</b>: no.</summary>
    public static readonly Setting<bool> PlayingTracksShowUpcoming =
        Setting.UiState("panel.playingTracks.showUpcoming", false, SettingsJson.Default.Boolean);
}

/// <summary>The source-generated serialisers of the values Kitara's settings hold (no reflection).</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(WindowSize))]
[JsonSerializable(typeof(WindowPosition))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(double))]
internal sealed partial class SettingsJson : JsonSerializerContext;
