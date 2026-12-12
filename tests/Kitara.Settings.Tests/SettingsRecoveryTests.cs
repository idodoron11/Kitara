using Microsoft.Extensions.Logging;

namespace Kitara.Settings.Tests;

/// <summary>Saves that are cut off, and files that cannot be read.</summary>
public sealed class SettingsRecoveryTests : SettingsTestBase
{
    [Fact]
    public void Each_save_keeps_the_file_before_it_as_the_one_backup()
    {
        SaveVolume(40);
        SaveVolume(50);
        SaveVolume(60);

        Assert.Contains("60", File.ReadAllText(PreferencesFile));
        Assert.Contains("50", File.ReadAllText(PreferencesFile + ".bak"));
        Assert.Equal(
            [SettingsStore.PreferencesFileName, SettingsStore.PreferencesFileName + ".bak"],
            Directory.GetFiles(_folder).Select(Path.GetFileName).Order());
    }

    [Fact]
    public void A_save_cut_off_while_writing_leaves_the_last_saved_values()
    {
        SaveVolume(40);
        File.WriteAllText(PreferencesFile + ".tmp", """{ "schemaVersion": 1, "player.vol"""); // the half-written next save

        using (var store = Open())
        {
            Assert.Equal(40, store.Get(TestSettings.Volume));
            Assert.Empty(store.Recoveries);
            store.Set(TestSettings.Volume, 50);
        }

        using var reopened = Open();
        Assert.Equal(50, reopened.Get(TestSettings.Volume));
    }

    [Fact]
    public void A_save_cut_off_while_swapping_the_files_leaves_the_backup_readable()
    {
        SaveVolume(40);
        SaveVolume(50);
        File.Delete(PreferencesFile); // the old file was moved to the backup, the new one not yet in place

        using var store = Open();

        Assert.Equal(40, store.Get(TestSettings.Volume));
        Assert.Empty(store.Recoveries);
    }

    [Fact]
    public void A_damaged_file_falls_back_to_its_backup_and_is_reported()
    {
        SaveVolume(40);
        SaveVolume(50);
        File.WriteAllText(PreferencesFile, "{ \"schemaVersion\": 1, \"player.volume\": 5"); // damaged

        using (var store = Open())
        {
            Assert.Equal(40, store.Get(TestSettings.Volume));
            Assert.Equal([new SettingsRecovery(SettingScope.Preferences, SettingsFallback.Backup)], store.Recoveries);
        }

        Assert.Contains(_log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains(SettingsStore.PreferencesFileName));
        Assert.Single(Directory.GetFiles(_folder, "preferences.corrupted-*.json"));
        using var reopened = Open();
        Assert.Equal(40, reopened.Get(TestSettings.Volume));
        Assert.Empty(reopened.Recoveries); // reported once: the restored file reads cleanly next time
    }

    [Fact]
    public void A_damaged_file_with_a_damaged_backup_falls_back_to_the_defaults()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(UiStateFile, "not json");
        File.WriteAllText(UiStateFile + ".bak", "[1, 2]");

        using var store = Open();

        Assert.Equal(240, store.Get(TestSettings.SplitterWidth));
        Assert.Equal([new SettingsRecovery(SettingScope.UiState, SettingsFallback.Defaults)], store.Recoveries);
        Assert.Contains(_log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains(SettingsStore.UiStateFileName));
    }

    [Fact]
    public void A_damaged_ui_state_file_never_touches_the_preferences()
    {
        SaveVolume(40);
        File.WriteAllText(UiStateFile, "not json");

        using var store = Open();

        Assert.Equal(40, store.Get(TestSettings.Volume));
        Assert.Equal([new SettingsRecovery(SettingScope.UiState, SettingsFallback.Defaults)], store.Recoveries);
    }

    private void SaveVolume(int volume)
    {
        using var store = Open();
        store.Set(TestSettings.Volume, volume);
    }
}
