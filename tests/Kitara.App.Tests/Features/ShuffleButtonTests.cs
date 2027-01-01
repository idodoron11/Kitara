using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Kitara.App.Controls;
using Kitara.App.Features.NowPlaying;
using Kitara.Platform;
using Kitara.Playback;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests.Features;

/// <summary>
/// Shuffle from the main window: the player bar's button, the <b>Command</b>, the check mark in the
/// Controls menu, and the <b>Preference</b> that keeps it.
/// </summary>
public sealed class ShuffleButtonTests : MainWindowTestBase
{
    private void ClickShuffle(Window window, bool turnsOn)
    {
        var button = Part<Button>(window, "ShuffleButton");
        Click(window, button);
        UiWaitForShuffle(turnsOn);
    }

    private void UiWaitForShuffle(bool on) => UiWaitUntil(() => _viewModel.PlayerBar.IsShuffled == on, $"shuffle is {on}");

    [AvaloniaFact]
    public void The_player_bars_shuffle_button_turns_it_on_and_off_and_shows_which()
    {
        var window = ShowWindow(HostOs.Windows);
        (bool On, bool Off, object? Tip) Shown() =>
            (Part<Icon>(window, "ShuffleOnIcon").IsVisible, Part<Icon>(window, "ShuffleOffIcon").IsVisible, ToolTip.GetTip(Part<Button>(window, "ShuffleButton")));

        Assert.Equal((false, true, "Shuffle Off [/On]"), Shown());
        ClickShuffle(window, turnsOn: true);
        Assert.Equal((true, false, "Shuffle On [/Off]"), Shown());
        Assert.True(_nowPlaying.Current.IsShuffled);
        ClickShuffle(window, turnsOn: false);
        Assert.Equal((false, true, "Shuffle Off [/On]"), Shown());
        window.Close();
    }

    [AvaloniaFact]
    public async Task Shuffle_is_kept_as_a_preference_and_follows_it()
    {
        Assert.False(NowPlayingSettings.Shuffle.Default);
        var window = ShowWindow(HostOs.Windows);
        await window.Commands.RunAsync("GeneralToggleShuffle");
        Assert.True(_settings.Get(NowPlayingSettings.Shuffle));
        UiWaitForShuffle(true);

        _settings.Set(NowPlayingSettings.Shuffle, false); // as loading a settings snapshot does
        UiWaitForShuffle(false);
        _settings.Set(NowPlayingSettings.Shuffle, true);
        window.Close();

        // The next start.
        using var nowPlaying = new NowPlaying(_player, _library, NullLogger<NowPlaying>.Instance);
        using var viewModel = new MainWindowViewModel(nowPlaying, _library, _settings, _presets);
        UiWaitUntil(() => viewModel.PlayerBar.IsShuffled, "shuffle is back");
    }

    [AvaloniaFact]
    public void The_controls_menu_checks_shuffle_while_it_is_on()
    {
        var window = ShowWindow(HostOs.Windows);
        bool IsChecked()
        {
            var item = MainMenuDriver.Find(window, "Controls", "Shuffle");
            Assert.Equal(MenuItemToggleType.CheckBox, item.ToggleType);
            var isChecked = item.IsChecked;
            Part<Button>(window, "TitleButton").Flyout!.Hide();
            return isChecked;
        }

        Assert.False(IsChecked());
        MainMenuDriver.Click(window, "Controls", "Shuffle");
        Part<Button>(window, "TitleButton").Flyout!.Hide();
        UiWaitForShuffle(true);
        Assert.True(IsChecked());
        window.Close();
    }

    [AvaloniaFact]
    public void The_macOS_menu_checks_shuffle_as_it_changes()
    {
        var window = ShowWindow(HostOs.MacOS);
        var menu = NativeMenu.GetMenu(window)!;
        NativeMenuItem Item() => menu.Items.OfType<NativeMenuItem>().Single(i => i.Header == "Controls")
            .Menu!.Items.OfType<NativeMenuItem>().Single(i => i.Header == "Shuffle");
        Assert.False(Item().IsChecked);

        _settings.Set(NowPlayingSettings.Shuffle, true);

        UiWaitUntil(() => Item().IsChecked, "it is checked");
        window.Close();
    }
}
