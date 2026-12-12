using System.Text.Json.Serialization;

namespace Kitara.Settings.Tests;

/// <summary>Settings declared by the tests only, so the store is tested without depending on Kitara's own list.</summary>
internal static class TestSettings
{
    public static readonly Setting<int> Volume =
        Setting.Preference("player.volume", 100, TestJson.Default.Int32, PreferencesTab.Player);

    public static readonly Setting<string> Language =
        Setting.Preference("general.language", "en", TestJson.Default.String, PreferencesTab.General, requiresRestart: true);

    public static readonly Setting<int> SplitterWidth =
        Setting.UiState("ui.splitter.width", 240, TestJson.Default.Int32);
}

[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(string))]
internal sealed partial class TestJson : JsonSerializerContext;
