using Avalonia.Headless.XUnit;
using Kitara.Playback;
using Kitara.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests.Features;

/// <summary>The message bar's notice when a settings file could not be read at start-up (a real settings store in a temporary folder).</summary>
public sealed class SettingsRecoveryMessageTests : PlaybackTestBase
{
    private readonly EqualiserPresetStore _presets = new("not read", NullLogger<EqualiserPresetStore>.Instance);

    private string SettingsFolder => Path.Combine(_folder, "settings");

    [AvaloniaFact]
    public void Settings_that_read_cleanly_show_no_message()
    {
        using var settings = OpenSettings();
        using var viewModel = new MainWindowViewModel(_nowPlaying, _library, settings, _presets);

        viewModel.Message.ShowSettingsRecoveries(settings.Recoveries);

        Assert.False(viewModel.Message.IsVisible);
    }

    [AvaloniaFact]
    public void Damaged_preferences_restored_from_the_backup_are_reported()
    {
        Directory.CreateDirectory(SettingsFolder);
        File.WriteAllText(Path.Combine(SettingsFolder, SettingsStore.PreferencesFileName), "damaged");
        File.WriteAllText(Path.Combine(SettingsFolder, SettingsStore.PreferencesFileName + ".bak"), "{ \"schemaVersion\": 1 }");

        using var reopened = OpenSettings();
        using var viewModel = new MainWindowViewModel(_nowPlaying, _library, reopened, _presets);
        viewModel.Message.ShowSettingsRecoveries(reopened.Recoveries);

        Assert.True(viewModel.Message.IsVisible);
        Assert.Equal("Your preferences could not be read, so Kitara restored them from their backup.", viewModel.Message.Text);
    }

    [AvaloniaFact]
    public void Both_files_lost_are_reported_in_one_message()
    {
        Directory.CreateDirectory(SettingsFolder);
        File.WriteAllText(Path.Combine(SettingsFolder, SettingsStore.PreferencesFileName), "damaged");
        File.WriteAllText(Path.Combine(SettingsFolder, SettingsStore.UiStateFileName), "damaged");

        using var settings = OpenSettings();
        using var viewModel = new MainWindowViewModel(_nowPlaying, _library, settings, _presets);
        viewModel.Message.ShowSettingsRecoveries(settings.Recoveries);

        Assert.Equal(
            "Your preferences could not be read, so Kitara is using its default settings. "
            + "Kitara's remembered window layout could not be read, so the windows are back to their defaults.",
            viewModel.Message.Text);
    }

    private SettingsStore OpenSettings() => SettingsStore.Open(SettingsFolder, NullLogger<SettingsStore>.Instance);
}
