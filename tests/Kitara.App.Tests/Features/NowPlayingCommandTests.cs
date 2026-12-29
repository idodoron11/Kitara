using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Kitara.App.Commands;
using Kitara.Playback;
using Kitara.Tags.Tests;

namespace Kitara.App.Tests.Features;

/// <summary>
/// Moving through the <b>Now Playing list</b> from the main window: the player bar's buttons, the
/// <b>Commands</b>, the media keys and the mouse's side buttons.
/// </summary>
public sealed class NowPlayingCommandTests : MainWindowTestBase
{
    /// <summary>The window over a Library of two albums, A1 and A2, B1 and B2, listed in that order.</summary>
    private async Task<MainWindow> ShowAlbumsAsync()
    {
        foreach (var name in new[] { "A1", "A2", "B1", "B2" })
        {
            TaggedMedia.Mp3(_music, name + ".mp3", new TestTags(Title: name, Album: name[..1], TrackNo: (uint)(name[1] - '0')));
        }

        var window = ShowWindow();
        await AddMusicAsync(4);
        return window;
    }

    private async Task PlayAsync(int row, string name)
    {
        await _nowPlaying.PlayNowAsync(_viewModel.TrackList.Rows.Tracks, row);
        UiWaitUntilPlays(name);
    }

    private void UiWaitUntilPlays(string name) =>
        UiWaitUntil(() => _viewModel.PlayerBar.IsPlaying && _viewModel.PlayerBar.DisplayName == name, $"{name} plays");

    [AvaloniaFact]
    public async Task The_player_bars_previous_and_next_buttons_move_through_the_list()
    {
        var window = await ShowAlbumsAsync();
        Assert.False(Part<Button>(window, "PreviousButton").IsEffectivelyEnabled);
        Assert.False(Part<Button>(window, "NextButton").IsEffectivelyEnabled);
        await PlayAsync(1, "A2");

        Click(window, Part<Button>(window, "NextButton"));
        UiWaitUntilPlays("B1");
        Click(window, Part<Button>(window, "PreviousButton"));
        UiWaitUntilPlays("A2");

        Assert.Equal("Previous Track", ToolTip.GetTip(Part<Button>(window, "PreviousButton")));
        Assert.Equal("Next Track", ToolTip.GetTip(Part<Button>(window, "NextButton")));
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_media_keys_drive_playback_while_the_window_has_focus()
    {
        var window = await ShowAlbumsAsync();
        await PlayAsync(0, "A1");

        Press(window, Key.MediaNextTrack);
        UiWaitUntilPlays("A2");
        Press(window, Key.MediaPreviousTrack);
        UiWaitUntilPlays("A1");
        Press(window, Key.MediaPlayPause);
        UiWaitUntil(() => _nowPlaying.Current.State == PlayerState.Paused, "paused");
        Press(window, Key.MediaStop);
        UiWaitUntil(() => _nowPlaying.Current.State == PlayerState.Stopped, "stopped");
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_mouse_side_buttons_go_back_and_forward_as_their_preferences_say()
    {
        var window = await ShowAlbumsAsync();
        await PlayAsync(0, "A1");

        Click(window, window, MouseButton.XButton2);
        UiWaitUntilPlays("A2");
        Click(window, window, MouseButton.XButton1);
        UiWaitUntilPlays("A1");

        _settings.Set(HotkeySettings.MouseXButton2, "PlaybackNextAlbum");
        Click(window, window, MouseButton.XButton2);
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
        File.Delete(Path.Combine(_folder, "music", "A2.mp3")); // before A1 plays: that is so short that the next is opened at once
        await PlayAsync(0, "A1");

        Click(window, Part<Button>(window, "NextButton"));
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
