using System.Text.Json.Nodes;

namespace Kitara.Settings.Tests;

public sealed class UiStateSettingsTests : SettingsTestBase
{
    [Fact]
    public void The_main_window_starts_at_the_factory_size()
    {
        using var store = Open();

        Assert.Equal(new WindowSize(1400, 832), store.Get(UiStateSettings.MainWindowSize));
    }

    [Fact]
    public void The_main_window_size_is_ui_state_kept_as_readable_json()
    {
        using (var store = Open()) store.Set(UiStateSettings.MainWindowSize, new WindowSize(1000.5, 700));

        var file = JsonNode.Parse(File.ReadAllText(UiStateFile))!;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{ "width": 1000.5, "height": 700 }"""), file["window.main.size"]));
        Assert.False(File.Exists(PreferencesFile));
        using var reopened = Open();
        Assert.Equal(new WindowSize(1000.5, 700), reopened.Get(UiStateSettings.MainWindowSize));
    }
}
