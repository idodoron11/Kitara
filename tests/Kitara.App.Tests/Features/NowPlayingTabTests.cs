using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.App.Commands;
using Kitara.App.Features.NowPlaying;
using Kitara.App.Features.Preferences;
using Kitara.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests.Features;

/// <summary>The Now Playing tab of the Preferences dialog, headless, over a real settings store.</summary>
public sealed class NowPlayingTabTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "kitara-now-playing-tab-" + Guid.NewGuid().ToString("N"));
    private readonly SettingsStore _settings;
    private readonly CommandDispatcher _commands = new();
    private readonly Window _owner = new() { Width = 1280, Height = 800 };

    public NowPlayingTabTests()
    {
        _settings = SettingsStore.Open(_folder, NullLogger<SettingsStore>.Instance);
        foreach (var name in new[] { "PlaybackPlayNow", "PlaybackPlayNext", "PlaybackPlayLast" }) _commands.Register(name, () => { });
        _owner.Show();
    }

    public void Dispose()
    {
        _owner.Close();
        _settings.Dispose();
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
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

    private PreferencesWindow Open()
    {
        _ = new PreferencesDialog(new PreferencesContext(_settings, new NoExit()), () => [new PlayActionsSection(_commands)]).ShowAsync(_owner);
        Dispatcher.UIThread.RunJobs();
        return _owner.OwnedWindows.OfType<PreferencesWindow>().Single();
    }

    private static T Part<T>(Visual root, string name) where T : Control => root.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static void Save(PreferencesWindow window)
    {
        Part<Button>(window, "SaveButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void It_starts_with_the_defaults_and_keeps_what_is_chosen()
    {
        var window = Open();
        Assert.Equal("Play Now", Part<ComboBox>(window, "DoubleClickWhenStopped").SelectedItem);
        Assert.Equal("Play Now", Part<ComboBox>(window, "DoubleClickWhenPlaying").SelectedItem);
        Assert.Equal(
            [("Clear list and play selected tracks only", false), ("Clear list and play album only", false), ("Clear list and play all tracks", true), ("Queue selected tracks next and play now", false)],
            window.GetVisualDescendants().OfType<RadioButton>().Select(b => (((TextBlock)b.Content!).Text!, b.IsChecked == true)));
        Assert.True(Part<CheckBox>(window, "WarnAboutDuplicates").IsChecked);

        Part<ComboBox>(window, "DoubleClickWhenStopped").SelectedItem = "Queue Last";
        Part<ComboBox>(window, "DoubleClickWhenPlaying").SelectedItem = "Queue Next";
        Part<RadioButton>(window, "PlayNowAlbum").IsChecked = true;
        Part<CheckBox>(window, "WarnAboutDuplicates").IsChecked = false;
        Save(window);

        Assert.Equal(DoubleClickAction.QueueLast, _settings.Get(PlayActionSettings.DoubleClickWhenStopped));
        Assert.Equal(DoubleClickAction.QueueNext, _settings.Get(PlayActionSettings.DoubleClickWhenPlaying));
        Assert.Equal(PlayNowAction.PlayAlbum, _settings.Get(PlayActionSettings.PlayNow));
        Assert.Equal(DuplicateWarning.AddAll, _settings.Get(PlayActionSettings.Duplicates));
        window = Open();
        Assert.Equal("Queue Next", Part<ComboBox>(window, "DoubleClickWhenPlaying").SelectedItem);
        Assert.True(Part<RadioButton>(window, "PlayNowAlbum").IsChecked);
        window.Close();
    }

    [AvaloniaFact]
    public void The_note_about_queue_next_shows_while_it_is_chosen_for_while_playing()
    {
        var window = Open();
        var note = Part<TextBlock>(window, "QueueNextNote");
        Part<ComboBox>(window, "DoubleClickWhenStopped").SelectedItem = "Queue Next";
        Assert.False(note.IsVisible);

        Part<ComboBox>(window, "DoubleClickWhenPlaying").SelectedItem = "Queue Next";
        Assert.True(note.IsVisible);
        Part<ComboBox>(window, "DoubleClickWhenPlaying").SelectedItem = "Queue Last";
        Assert.False(note.IsVisible);
        Save(window);
    }

    [AvaloniaFact]
    public void Play_shuffled_is_offered_once_its_command_works()
    {
        var window = Open();
        Assert.Equal(["Play Now", "Queue Next", "Queue Last"], Part<ComboBox>(window, "DoubleClickWhenPlaying").Items);
        window.Close();

        _commands.Register("PlaybackPlayAllInPanelShuffled", () => { });
        window = Open();
        Assert.Equal(["Play Now", "Queue Next", "Queue Last", "Play Shuffled"], Part<ComboBox>(window, "DoubleClickWhenPlaying").Items);
        window.Close();
    }

    [AvaloniaFact]
    public void A_kept_answer_to_leave_duplicates_out_shows_as_no_warning_and_stays()
    {
        _settings.Set(PlayActionSettings.Duplicates, DuplicateWarning.LeaveOut);
        var window = Open();
        Assert.False(Part<CheckBox>(window, "WarnAboutDuplicates").IsChecked);
        Save(window);
        Assert.Equal(DuplicateWarning.LeaveOut, _settings.Get(PlayActionSettings.Duplicates));

        window = Open();
        Part<CheckBox>(window, "WarnAboutDuplicates").IsChecked = true;
        Save(window);
        Assert.Equal(DuplicateWarning.Ask, _settings.Get(PlayActionSettings.Duplicates));
    }
}
