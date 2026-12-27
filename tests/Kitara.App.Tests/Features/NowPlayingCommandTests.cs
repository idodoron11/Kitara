using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.App.Commands;
using Kitara.Playback;
using Kitara.Settings;
using Kitara.Tags.Tests;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests.Features;

/// <summary>
/// Moving through the <b>Now Playing list</b> from the main window: the player bar's buttons, the
/// <b>Commands</b>, the media keys and the mouse's side buttons.
/// </summary>
public sealed class NowPlayingCommandTests : PlaybackTestBase
{
    private readonly MainWindowViewModel _viewModel;
    private readonly SettingsStore _settings;

    public NowPlayingCommandTests()
    {
        _viewModel = new MainWindowViewModel(_nowPlaying, _library);
        _settings = SettingsStore.Open(Path.Combine(_folder, "settings"), NullLogger<SettingsStore>.Instance);
    }

    public override void Dispose()
    {
        _viewModel.Dispose();
        _settings.Dispose();
        base.Dispose();
    }

    /// <summary>The window over a Library of two albums, A1 and A2, B1 and B2, listed in that order.</summary>
    private async Task<MainWindow> ShowAlbumsAsync()
    {
        var music = Directory.CreateDirectory(Path.Combine(_folder, "music")).FullName;
        foreach (var name in new[] { "A1", "A2", "B1", "B2" })
        {
            TaggedMedia.Mp3(music, name + ".mp3", new TestTags(Title: name, Album: name[..1], TrackNo: (uint)(name[1] - '0')));
        }

        var window = new MainWindow { DataContext = _viewModel, Settings = _settings };
        window.Show();
        await _viewModel.TrackList.AddCommand.ExecuteAsync(new[] { music });
        UiWaitUntil(() => _viewModel.TrackList.Rows.Count == 4, "the tracks are listed");
        return window;
    }

    private async Task PlayAsync(int row, string name)
    {
        await _nowPlaying.PlayNowAsync(_viewModel.TrackList.Rows.Tracks, row);
        UiWaitUntilPlays(name);
    }

    private void UiWaitUntilPlays(string name) =>
        UiWaitUntil(() => _viewModel.PlayerBar.IsPlaying && _viewModel.PlayerBar.DisplayName == name, $"{name} plays");

    private static Button Button(Window window, string name) => window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name);

    private static void Click(Window window, string name)
    {
        var button = Button(window, name);
        var centre = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
        window.MouseDown(centre, MouseButton.Left);
        window.MouseUp(centre, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private static void ClickSideButton(Window window, MouseButton button)
    {
        var centre = new Point(window.Bounds.Width / 2, window.Bounds.Height / 2);
        window.MouseDown(centre, button);
        window.MouseUp(centre, button);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task The_player_bars_previous_and_next_buttons_move_through_the_list()
    {
        var window = await ShowAlbumsAsync();
        Assert.False(Button(window, "PreviousButton").IsEffectivelyEnabled);
        Assert.False(Button(window, "NextButton").IsEffectivelyEnabled);
        await PlayAsync(1, "A2");

        Click(window, "NextButton");
        UiWaitUntilPlays("B1");
        Click(window, "PreviousButton");
        UiWaitUntilPlays("A2");

        Assert.Equal("Previous Track", ToolTip.GetTip(Button(window, "PreviousButton")));
        Assert.Equal("Next Track", ToolTip.GetTip(Button(window, "NextButton")));
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_media_keys_drive_playback_while_the_window_has_focus()
    {
        var window = await ShowAlbumsAsync();
        await PlayAsync(0, "A1");

        window.KeyPress(Key.MediaNextTrack, RawInputModifiers.None, PhysicalKey.None, null);
        UiWaitUntilPlays("A2");
        window.KeyPress(Key.MediaPreviousTrack, RawInputModifiers.None, PhysicalKey.None, null);
        UiWaitUntilPlays("A1");
        window.KeyPress(Key.MediaPlayPause, RawInputModifiers.None, PhysicalKey.None, null);
        UiWaitUntil(() => _nowPlaying.Current.State == PlayerState.Paused, "paused");
        window.KeyPress(Key.MediaStop, RawInputModifiers.None, PhysicalKey.None, null);
        UiWaitUntil(() => _nowPlaying.Current.State == PlayerState.Stopped, "stopped");
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_mouse_side_buttons_go_back_and_forward_as_their_preferences_say()
    {
        var window = await ShowAlbumsAsync();
        await PlayAsync(0, "A1");

        ClickSideButton(window, MouseButton.XButton2);
        UiWaitUntilPlays("A2");
        ClickSideButton(window, MouseButton.XButton1);
        UiWaitUntilPlays("A1");

        _settings.Set(HotkeySettings.MouseXButton2, "PlaybackNextAlbum");
        ClickSideButton(window, MouseButton.XButton2);
        UiWaitUntilPlays("B1");
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_album_commands_jump_between_albums()
    {
        var window = await ShowAlbumsAsync();
        await PlayAsync(0, "A1");

        await window.Commands.RunAsync("PlaybackNextAlbum");
        UiWaitUntilPlays("B1");
        await window.Commands.RunAsync("PlaybackPreviousAlbum");
        UiWaitUntilPlays("A1");
        window.Close();
    }

    [AvaloniaFact]
    public async Task Jump_to_random_plays_a_track_of_the_current_view_even_when_nothing_plays()
    {
        var window = await ShowAlbumsAsync();

        await window.Commands.RunAsync("PlaybackJumpToRandom");

        Assert.Equal(PlayerState.Playing, _nowPlaying.Current.State);
        Assert.Equal(_viewModel.TrackList.Rows.Tracks, _nowPlaying.Current.Entries.Select(entry => entry.Track!.Value));
        window.Close();
    }

    [AvaloniaFact]
    public async Task An_entry_that_is_passed_over_shows_its_message_while_the_next_plays()
    {
        var window = await ShowAlbumsAsync();
        await PlayAsync(0, "A1");
        File.Delete(Path.Combine(_folder, "music", "A2.mp3"));

        Click(window, "NextButton");
        UiWaitUntilPlays("B1");
        UiWaitUntil(() => _viewModel.Message.IsVisible, "the message shows");
        Assert.Equal("Can't play \u201cA2.mp3\u201d: the file could not be read.", _viewModel.Message.Text);

        _viewModel.Message.DismissCommand.Execute(null);
        _nowPlaying.Seek(TimeSpan.FromSeconds(1));
        UiWaitUntil(() => _viewModel.PlayerBar.ElapsedText == "0:01", "the position moves");
        Assert.False(_viewModel.Message.IsVisible); // dismissed stays dismissed
        window.Close();
    }
}
