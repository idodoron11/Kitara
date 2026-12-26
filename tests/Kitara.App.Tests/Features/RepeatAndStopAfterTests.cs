using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.App.Controls;
using Kitara.App.Features.NowPlaying;
using Kitara.App.Frame;
using Kitara.Audio.Tests;
using Kitara.Platform;
using Kitara.Playback;
using Kitara.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests.Features;

/// <summary>
/// Repeat and Stop After Current from the main window: the player bar's button, the <b>Commands</b>, the
/// check marks in the menus, the header bar's captions, and Repeat kept as a <b>Preference</b>.
/// </summary>
public sealed class RepeatAndStopAfterTests : PlaybackTestBase
{
    private readonly SettingsStore _settings;
    private readonly MainWindowViewModel _viewModel;

    public RepeatAndStopAfterTests()
    {
        _settings = SettingsStore.Open(Path.Combine(_folder, "settings"), NullLogger<SettingsStore>.Instance);
        _viewModel = new MainWindowViewModel(_nowPlaying, _library, _settings);
    }

    public override void Dispose()
    {
        _viewModel.Dispose();
        _settings.Dispose();
        base.Dispose();
    }

    private MainWindow ShowWindow(HostOs os)
    {
        var window = new MainWindow { HostOs = os, DataContext = _viewModel, Settings = _settings };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static T Part<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static void ClickRepeat(Window window)
    {
        var button = Part<Button>(window, "RepeatButton");
        var centre = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
        window.MouseDown(centre, MouseButton.Left);
        window.MouseUp(centre, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private void UiWaitForRepeat(RepeatMode mode) => UiWaitUntil(() => _viewModel.PlayerBar.Repeat == mode, $"repeat is {mode}");

    private async Task PlayFileAsync()
    {
        await _viewModel.OpenCommand.ExecuteAsync(TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 10 * 48000));
        UiWaitUntil(() => _viewModel.PlayerBar.IsPlaying, "playing");
    }

    private static string ShownRepeatIcon(Window window) =>
        window.GetVisualDescendants().OfType<Icon>().Single(i => i.Name?.StartsWith("Repeat", StringComparison.Ordinal) == true && i.IsVisible).Name!;

    [AvaloniaFact]
    public void The_player_bars_repeat_button_goes_from_off_to_all_to_one_and_shows_each()
    {
        var window = ShowWindow(HostOs.Windows);
        var seen = new List<(string Icon, object? Tip)>();
        void Note() => seen.Add((ShownRepeatIcon(window), ToolTip.GetTip(Part<Button>(window, "RepeatButton"))));

        Note();
        foreach (var mode in new[] { RepeatMode.All, RepeatMode.One, RepeatMode.Off })
        {
            ClickRepeat(window);
            UiWaitForRepeat(mode);
            Note();
        }

        Assert.Equal(
            [
                ("RepeatOffIcon", "Repeat Off [/On/ One]"), ("RepeatAllIcon", "Repeat On [/One/ Off]"),
                ("RepeatOneIcon", "Repeat One [/Off/ On]"), ("RepeatOffIcon", "Repeat Off [/On/ One]"),
            ],
            seen);
        window.Close();
    }

    [AvaloniaFact]
    public void Two_quick_clicks_move_two_steps()
    {
        var window = ShowWindow(HostOs.Windows);

        ClickRepeat(window);
        ClickRepeat(window);

        UiWaitForRepeat(RepeatMode.One);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Repeat_is_kept_as_a_preference_and_follows_it()
    {
        Assert.Equal(RepeatMode.Off, NowPlayingSettings.Repeat.Default);
        var window = ShowWindow(HostOs.Windows);
        await window.Commands.RunAsync("GeneralToggleRepeatMode");
        Assert.Equal(RepeatMode.All, _settings.Get(NowPlayingSettings.Repeat));

        _settings.Set(NowPlayingSettings.Repeat, RepeatMode.One); // as loading a settings snapshot does
        UiWaitForRepeat(RepeatMode.One);
        window.Close();

        // The next start.
        using var nowPlaying = new NowPlaying(_player, _library, NullLogger<NowPlaying>.Instance);
        using var viewModel = new MainWindowViewModel(nowPlaying, _library, _settings);
        UiWaitUntil(() => viewModel.PlayerBar.Repeat == RepeatMode.One, "repeat is back");
    }

    [AvaloniaFact]
    public void The_main_menu_checks_repeat_for_all_and_for_one()
    {
        var window = ShowWindow(HostOs.Windows);
        var marks = new List<bool>();
        foreach (var next in new[] { RepeatMode.All, RepeatMode.One, RepeatMode.Off })
        {
            var item = MainMenuDriver.Find(window, "Controls", "Repeat");
            Assert.Equal(MenuItemToggleType.CheckBox, item.ToggleType);
            marks.Add(item.IsChecked);
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            UiWaitForRepeat(next);
            Part<Button>(window, "TitleButton").Flyout!.Hide();
        }

        Assert.Equal([false, true, true], marks);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_main_menu_checks_stop_after_current_while_it_is_set_and_other_commands_have_no_mark()
    {
        var window = ShowWindow(HostOs.Windows);
        await PlayFileAsync();
        bool IsChecked()
        {
            var isChecked = MainMenuDriver.Find(window, "Controls", "Stop After Current").IsChecked;
            Part<Button>(window, "TitleButton").Flyout!.Hide();
            return isChecked;
        }

        Assert.False(IsChecked());
        MainMenuDriver.Click(window, "Controls", "Stop After Current");
        Part<Button>(window, "TitleButton").Flyout!.Hide();
        UiWaitUntil(() => _viewModel.PlayerBar.IsStopAfterSet, "it is set");
        Assert.True(IsChecked());

        _nowPlaying.Stop();
        UiWaitUntil(() => !_viewModel.PlayerBar.IsStopAfterSet, "it is cleared");
        Assert.False(IsChecked());
        Assert.Equal(MenuItemToggleType.None, MainMenuDriver.Find(window, "Controls", "Stop").ToggleType);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_macOS_menu_shows_the_check_marks_as_they_change()
    {
        var window = ShowWindow(HostOs.MacOS);
        await PlayFileAsync();
        var menu = NativeMenu.GetMenu(window)!;
        NativeMenuItem Item(string header) => menu.Items.OfType<NativeMenuItem>().Single(i => i.Header == "Controls")
            .Menu!.Items.OfType<NativeMenuItem>().Single(i => i.Header == header);
        Assert.Equal(MenuItemToggleType.CheckBox, Item("Repeat").ToggleType);
        Assert.Equal(MenuItemToggleType.None, Item("Stop").ToggleType);
        Assert.False(Item("Repeat").IsChecked);
        Assert.False(Item("Stop After Current").IsChecked);

        _settings.Set(NowPlayingSettings.Repeat, RepeatMode.One);
        await window.Commands.RunAsync("PlaybackStopAfterCurrent");
        UiWaitUntil(() => Item("Repeat").IsChecked && Item("Stop After Current").IsChecked, "both are checked");

        _nowPlaying.Next(); // clears it, and no Command of the menu's ran
        UiWaitUntil(() => !Item("Stop After Current").IsChecked, "the mark goes away");
        window.Close();
    }

    [AvaloniaFact]
    public void The_header_bars_repeat_button_shows_its_on_caption_for_all_and_for_one()
    {
        _settings.Set(HeaderBarSettings.Buttons, [new HeaderButton("GeneralToggleRepeatMode", "Repeat off", "Repeat on")]);
        var window = ShowWindow(HostOs.Windows);
        string? Caption() => window.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("headerButton")).Content as string;

        Assert.Equal("Repeat off", Caption());
        foreach (var (mode, caption) in new[] { (RepeatMode.All, "Repeat on"), (RepeatMode.One, "Repeat on"), (RepeatMode.Off, "Repeat off") })
        {
            ClickRepeat(window); // the player bar's, not its own
            UiWaitForRepeat(mode);
            Assert.Equal(caption, Caption());
        }

        window.Close();
    }
}
