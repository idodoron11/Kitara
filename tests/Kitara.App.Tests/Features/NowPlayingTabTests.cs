using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.App.Commands;
using Kitara.App.Controls.TrackList;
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
        _ = new PreferencesDialog(new PreferencesContext(_settings, new NoExit()), () => [new NowPlayingSection(_commands), new ShuffleSection(), new PlaybackSection()]).ShowAsync(_owner);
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
            window.GetVisualDescendants().OfType<RadioButton>().Where(b => b.GroupName == "PlayNowAction").Select(b => (((TextBlock)b.Content!).Text!, b.IsChecked == true)));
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
    public void The_groups_are_the_list_then_shuffle_then_playback()
    {
        var window = Open();
        string[] names =
        [
            .. window.GetVisualDescendants().OfType<Control>()
                .Where(c => c is TextBlock { FontWeight: Avalonia.Media.FontWeight.SemiBold } or { Name: "ClearListOnRestart" or "KeepPlayed" or "ShuffleRandom" or "FollowCursor" or "MainPanelHighlightNone" })
                .Select(c => c is TextBlock heading ? heading.Text! : c.Name!)
                .SkipWhile(name => name != "Playing tracks list"),
        ];

        Assert.Equal(
            ["Playing tracks list", "ClearListOnRestart", "KeepPlayed", "Shuffle settings", "ShuffleRandom", "Playback", "FollowCursor", "MainPanelHighlightNone"],
            names);
        window.Close();
    }

    [AvaloniaFact]
    public void Played_tracks_stay_until_a_number_to_keep_is_ticked_and_five_is_proposed()
    {
        var window = Open();
        var check = Part<CheckBox>(window, "KeepPlayed");
        var number = Part<NumericUpDown>(window, "KeepPlayedCount");
        Assert.False(check.IsChecked);
        Assert.False(number.IsEnabled);
        Assert.Equal(5, number.Value);

        check.IsChecked = true;
        Assert.True(number.IsEnabled);
        Save(window);
        Assert.Equal(5, _settings.Get(NowPlayingSettings.KeepPlayed));

        window = Open();
        Part<NumericUpDown>(window, "KeepPlayedCount").Value = 10;
        Save(window);
        Assert.Equal(10, _settings.Get(NowPlayingSettings.KeepPlayed));

        window = Open();
        Assert.Equal(10, Part<NumericUpDown>(window, "KeepPlayedCount").Value);
        Part<CheckBox>(window, "KeepPlayed").IsChecked = false;
        Save(window);
        Assert.Equal(0, _settings.Get(NowPlayingSettings.KeepPlayed));
    }

    [AvaloniaFact]
    public void Following_the_cursor_and_the_two_highlights_are_off_until_chosen()
    {
        var window = Open();
        Assert.False(Part<CheckBox>(window, "FollowCursor").IsChecked);
        Assert.True(Part<RadioButton>(window, "PlayingTracksHighlightNone").IsChecked);
        Assert.True(Part<RadioButton>(window, "MainPanelHighlightNone").IsChecked);

        Part<CheckBox>(window, "FollowCursor").IsChecked = true;
        Part<RadioButton>(window, "PlayingTracksHighlightSelectRow").IsChecked = true;
        Part<RadioButton>(window, "MainPanelHighlightColourText").IsChecked = true;
        Save(window);

        Assert.True(_settings.Get(NowPlayingSettings.FollowCursor));
        Assert.Equal(PlayingHighlight.SelectRow, _settings.Get(NowPlayingSettings.HighlightInPlayingTracks));
        Assert.Equal(PlayingHighlight.ColourText, _settings.Get(NowPlayingSettings.HighlightInMainPanel));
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
