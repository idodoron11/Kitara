using System.Text.Json.Nodes;

namespace Kitara.Settings.Tests;

/// <summary>Reading and changing settings through the store, on a temporary folder.</summary>
public sealed class SettingsStoreTests : SettingsTestBase
{
    [Fact]
    public void An_empty_folder_reads_every_default()
    {
        using var store = Open();

        Assert.Equal(100, store.Get(TestSettings.Volume));
        Assert.Equal("en", store.Get(TestSettings.Language));
        Assert.Equal(240, store.Get(TestSettings.SplitterWidth));
    }

    [Fact]
    public void A_changed_value_is_read_back_after_reopening()
    {
        using (var store = Open())
        {
            store.Set(TestSettings.Volume, 40);
            store.Set(TestSettings.SplitterWidth, 300);
            Assert.Equal(40, store.Get(TestSettings.Volume));
        }

        using var reopened = Open();
        Assert.Equal(40, reopened.Get(TestSettings.Volume));
        Assert.Equal(300, reopened.Get(TestSettings.SplitterWidth));
        Assert.Equal("en", reopened.Get(TestSettings.Language));
    }

    [Fact]
    public void A_value_equal_to_its_default_is_not_written()
    {
        using (var store = Open())
        {
            store.Set(TestSettings.Volume, 100);
            store.Set(TestSettings.Language, "de");
        }

        var file = ReadJson(PreferencesFile);
        Assert.False(file.ContainsKey(TestSettings.Volume.Id));
        Assert.Equal("de", (string?)file[TestSettings.Language.Id]);
    }

    [Fact]
    public void Changing_a_value_back_to_its_default_removes_it_from_the_file()
    {
        using (var store = Open()) store.Set(TestSettings.Volume, 40);
        Assert.True(ReadJson(PreferencesFile).ContainsKey(TestSettings.Volume.Id));

        using (var store = Open()) store.Set(TestSettings.Volume, 100);

        Assert.False(ReadJson(PreferencesFile).ContainsKey(TestSettings.Volume.Id));
    }

    [Fact]
    public void Preferences_and_ui_state_are_separate_files_with_a_schema_version()
    {
        using (var store = Open())
        {
            store.Set(TestSettings.Volume, 40);
            store.Set(TestSettings.SplitterWidth, 300);
        }

        var preferences = ReadJson(PreferencesFile);
        var uiState = ReadJson(UiStateFile);
        Assert.Equal(1, (int?)preferences["schemaVersion"]);
        Assert.Equal(1, (int?)uiState["schemaVersion"]);
        Assert.True(preferences.ContainsKey(TestSettings.Volume.Id));
        Assert.False(preferences.ContainsKey(TestSettings.SplitterWidth.Id));
        Assert.True(uiState.ContainsKey(TestSettings.SplitterWidth.Id));
        Assert.False(uiState.ContainsKey(TestSettings.Volume.Id));
    }

    private static JsonObject ReadJson(string path) => JsonNode.Parse(File.ReadAllText(path))!.AsObject();
}
