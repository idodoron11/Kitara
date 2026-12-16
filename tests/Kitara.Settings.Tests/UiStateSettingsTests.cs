using System.Text.Json.Nodes;

namespace Kitara.Settings.Tests;

public sealed class UiStateSettingsTests : SettingsTestBase
{
    [Fact]
    public void The_main_window_starts_at_the_default_size()
    {
        using var store = Open();

        Assert.Equal(new WindowSize(1400, 832), store.Get(UiStateSettings.MainWindowSize));
    }

    [Fact]
    public void The_main_window_size_is_ui_state_kept_as_readable_json()
    {
        using (var store = Open()) store.Set(UiStateSettings.MainWindowSize, new WindowSize(1000.5, 700));

        var file = ReadJson(UiStateFile);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{ "width": 1000.5, "height": 700 }"""), file["window.main.size"]));
        Assert.False(File.Exists(PreferencesFile));
        using var reopened = Open();
        Assert.Equal(new WindowSize(1000.5, 700), reopened.Get(UiStateSettings.MainWindowSize));
    }

    [Fact]
    public void The_preferences_dialog_has_no_position_until_it_is_moved_and_then_keeps_it_as_ui_state()
    {
        using (var store = Open())
        {
            Assert.Null(store.Get(UiStateSettings.PreferencesWindowPosition));
            store.Set(UiStateSettings.PreferencesWindowPosition, new WindowPosition(120, -40));
        }

        var file = ReadJson(UiStateFile);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{ "x": 120, "y": -40 }"""), file["window.preferences.position"]));
        Assert.False(File.Exists(PreferencesFile));
        using var reopened = Open();
        Assert.Equal(new WindowPosition(120, -40), reopened.Get(UiStateSettings.PreferencesWindowPosition));
    }

    [Fact]
    public void The_main_window_has_no_position_and_is_not_maximised_until_it_is_closed_and_then_keeps_both_as_ui_state()
    {
        using (var store = Open())
        {
            Assert.Null(store.Get(UiStateSettings.MainWindowPosition));
            Assert.False(store.Get(UiStateSettings.MainWindowMaximised));
            store.Set(UiStateSettings.MainWindowPosition, new WindowPosition(-1800, 60));
            store.Set(UiStateSettings.MainWindowMaximised, true);
        }

        var file = ReadJson(UiStateFile);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{ "x": -1800, "y": 60 }"""), file["window.main.position"]));
        Assert.True(JsonNode.DeepEquals(JsonValue.Create(true), file["window.main.maximised"]));
        Assert.False(File.Exists(PreferencesFile));
        using var reopened = Open();
        Assert.Equal(new WindowPosition(-1800, 60), reopened.Get(UiStateSettings.MainWindowPosition));
        Assert.True(reopened.Get(UiStateSettings.MainWindowMaximised));
    }

    [Fact]
    public void The_toolbar_editor_has_no_position_until_it_is_moved_and_then_keeps_it_as_ui_state()
    {
        using (var store = Open())
        {
            Assert.Null(store.Get(UiStateSettings.ToolbarEditorWindowPosition));
            store.Set(UiStateSettings.ToolbarEditorWindowPosition, new WindowPosition(300, 200));
        }

        var file = ReadJson(UiStateFile);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{ "x": 300, "y": 200 }"""), file["window.toolbarEditor.position"]));
        using var reopened = Open();
        Assert.Equal(new WindowPosition(300, 200), reopened.Get(UiStateSettings.ToolbarEditorWindowPosition));
    }
}
