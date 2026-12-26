using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.App.Features.Preferences;
using Kitara.App.Features.Startup;
using Kitara.Playback;
using Kitara.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests.Features;

/// <summary>The start-up and close choices in the Preferences dialog, headless, over a real settings store.</summary>
public sealed class StartAndClosePreferencesTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "kitara-start-and-close-" + Guid.NewGuid().ToString("N"));
    private readonly SettingsStore _settings;
    private readonly Window _owner = new() { Width = 1280, Height = 800 };

    public StartAndClosePreferencesTests()
    {
        _settings = SettingsStore.Open(_folder, NullLogger<SettingsStore>.Instance);
        _owner.Show();
    }

    public void Dispose()
    {
        _owner.Close();
        _settings.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private sealed class NoExit : IApplicationExit
    {
        public void Exit()
        {
        }

        public void Restart()
        {
        }
    }

    private PreferencesWindow Show(PreferencesTab tab)
    {
        var dialog = new PreferencesDialog(
            new PreferencesContext(_settings, new NoExit()),
            () => [new OnStartupSection(), new NowPlayingSection(new Kitara.App.Commands.CommandDispatcher()), new ConfirmCloseSection()]);
        _ = dialog.ShowAsync(_owner, tab);
        Dispatcher.UIThread.RunJobs();
        return _owner.OwnedWindows.OfType<PreferencesWindow>().Single();
    }

    private static T Part<T>(PreferencesWindow window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static void Save(PreferencesWindow window)
    {
        Part<Button>(window, "SaveButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static string? PickedStartUp(PreferencesWindow window) =>
        window.GetVisualDescendants().OfType<RadioButton>().Single(r => r.IsChecked == true).Content as string;

    [AvaloniaFact]
    public void On_startup_offers_three_choices_and_does_nothing_by_default()
    {
        var window = Show(PreferencesTab.Player);

        Assert.Equal(["Do nothing", "Resume playback", "Resume position"], window.GetVisualDescendants().OfType<RadioButton>().Select(r => r.Content));
        Assert.Equal("Do nothing", PickedStartUp(window));
        Assert.Equal(StartUpMode.DoNothing, StartAndCloseSettings.StartUpModeOf(_settings));
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("StartupResumePlayback", "Resume playback", StartUpMode.ResumePlayback)]
    [InlineData("StartupResumePosition", "Resume position", StartUpMode.ResumePosition)]
    [InlineData("StartupDoNothing", "Do nothing", StartUpMode.DoNothing)]
    public void A_start_up_choice_replaces_the_one_before_and_is_kept(string button, string label, StartUpMode mode)
    {
        _settings.Set(StartAndCloseSettings.ResumePlayback, mode != StartUpMode.ResumePlayback);
        _settings.Set(StartAndCloseSettings.ResumePosition, mode == StartUpMode.ResumePlayback);
        var window = Show(PreferencesTab.Player);

        Part<RadioButton>(window, button).IsChecked = true;
        Save(window);

        Assert.Equal(mode, StartAndCloseSettings.StartUpModeOf(_settings));
        window = Show(PreferencesTab.Player);
        Assert.Equal(label, PickedStartUp(window));
        window.Close();
    }

    [AvaloniaFact]
    public void Resume_playback_wins_when_both_are_set_and_clearing_the_list_wins_over_both()
    {
        _settings.Set(StartAndCloseSettings.ResumePlayback, true);
        _settings.Set(StartAndCloseSettings.ResumePosition, true);
        Assert.Equal(StartUpMode.ResumePlayback, StartAndCloseSettings.StartUpModeOf(_settings));
        var window = Show(PreferencesTab.Player);
        Assert.Equal("Resume playback", PickedStartUp(window));
        window.Close();

        window = Show(PreferencesTab.NowPlaying);
        var clear = Part<CheckBox>(window, "ClearListOnRestart");
        Assert.False(clear.IsChecked);
        clear.IsChecked = true;
        Save(window);

        Assert.Equal(StartUpMode.ClearList, StartAndCloseSettings.StartUpModeOf(_settings));
    }

    [AvaloniaFact]
    public void The_close_confirmation_is_off_until_ticked()
    {
        var window = Show(PreferencesTab.General);
        var confirm = Part<CheckBox>(window, "ConfirmCloseWhilePlaying");
        Assert.False(confirm.IsChecked);

        confirm.IsChecked = true;
        Save(window);

        Assert.True(_settings.Get(StartAndCloseSettings.ConfirmCloseWhilePlaying));
    }
}
