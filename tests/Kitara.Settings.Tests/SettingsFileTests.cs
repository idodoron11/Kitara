using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace Kitara.Settings.Tests;

/// <summary>When and how the store writes its files, and how it reads files it did not write itself.</summary>
public sealed class SettingsFileTests : SettingsTestBase
{
    [Fact]
    public void Changes_are_saved_two_seconds_after_the_last_one()
    {
        using var store = Open();

        store.Set(TestSettings.Volume, 40);
        _time.Advance(TimeSpan.FromSeconds(1.5));
        store.Set(TestSettings.Volume, 50); // starts the pause again
        _time.Advance(TimeSpan.FromSeconds(1.5));
        Assert.False(File.Exists(PreferencesFile));

        _time.Advance(TimeSpan.FromSeconds(0.5));
        Assert.Equal(50, (int?)ReadJson(PreferencesFile)[TestSettings.Volume.Id]);
    }

    [Fact]
    public void Unsaved_changes_are_saved_on_exit()
    {
        var store = Open();
        store.Set(TestSettings.SplitterWidth, 300);
        Assert.False(File.Exists(UiStateFile));

        store.Dispose();

        Assert.Equal(300, (int?)ReadJson(UiStateFile)[TestSettings.SplitterWidth.Id]);
    }

    [Fact]
    public void Text_values_are_written_as_they_read_for_a_person_editing_the_file()
    {
        using (var store = Open()) store.Set(TestSettings.Language, "Ctrl+Alt+K ‘Zoë’ <&>");

        var text = File.ReadAllText(PreferencesFile);
        Assert.Contains("\"Ctrl+Alt+K ‘Zoë’ <&>\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Keys_this_build_does_not_know_survive_a_load_and_save()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(PreferencesFile, """
            { "schemaVersion": 1, "future.feature": { "on": true, "level": 3 }, "player.volume": 40 }
            """);

        using (var store = Open()) store.Set(TestSettings.Volume, 60);

        var file = ReadJson(PreferencesFile);
        Assert.Equal(60, (int?)file[TestSettings.Volume.Id]);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{ "on": true, "level": 3 }"""), file["future.feature"]));
    }

    [Fact]
    public void A_migration_rewrites_an_older_file_before_its_values_are_read()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(PreferencesFile, """{ "volume": 40 }"""); // no schemaVersion: version 0
        var renameVolume = new SettingsMigration(0, root =>
        {
            var volume = root["volume"];
            root.Remove("volume");
            root["player.volume"] = volume;
        });
        var schema = SettingsSchema.Current with { Preferences = new SettingsFileSchema(1, [renameVolume]) };

        using (var store = Open(schema))
        {
            Assert.Equal(40, store.Get(TestSettings.Volume));
            store.Set(TestSettings.Language, "de");
        }

        var file = ReadJson(PreferencesFile);
        Assert.Equal(1, (int?)file["schemaVersion"]);
        Assert.False(file.ContainsKey("volume"));
        Assert.Equal(40, (int?)file[TestSettings.Volume.Id]);
    }

    [Fact]
    public void A_file_from_a_newer_kitara_keeps_its_version_and_its_values()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(PreferencesFile, """{ "schemaVersion": 7, "player.volume": 40, "new.setting": "x" }""");

        using (var store = Open())
        {
            Assert.Equal(40, store.Get(TestSettings.Volume));
            store.Set(TestSettings.Language, "de");
        }

        var file = ReadJson(PreferencesFile);
        Assert.Equal(7, (int?)file["schemaVersion"]);
        Assert.Equal("x", (string?)file["new.setting"]);
    }

    [Fact]
    public void A_stored_value_of_the_wrong_type_reads_as_the_default_and_is_kept()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(PreferencesFile, """{ "schemaVersion": 1, "player.volume": "loud" }""");

        using (var store = Open())
        {
            Assert.Equal(100, store.Get(TestSettings.Volume));
            store.Set(TestSettings.Language, "de");
        }

        Assert.Equal("loud", (string?)ReadJson(PreferencesFile)[TestSettings.Volume.Id]);
        Assert.Contains(_log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("player.volume"));
    }
}
