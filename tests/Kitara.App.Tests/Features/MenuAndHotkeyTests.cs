using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.App.Commands;
using Kitara.App.Controls.TrackList;
using Kitara.App.Features.Preferences;
using Kitara.App.Theme;
using Kitara.Audio.Tests;
using Kitara.Platform;
using Kitara.Playback;
using Kitara.Settings;
using Kitara.Tags.Tests;

namespace Kitara.App.Tests.Features;

/// <summary>
/// The main menu and the default <b>Hotkeys</b> in the main window, headless, with real Playback
/// over capture output and a real <b>Library</b>. Exiting and restarting go to a fake; the OS
/// pickers are stood in for.
/// </summary>
public sealed class MenuAndHotkeyTests : MainWindowTestBase
{
    private MainWindow ShowWindow(HostOs? os = null) => ShowWindow(os, sections: _ => [new LanguageSection(English)]);

    /// <summary>Opens a 10 s file and pauses it at 0.</summary>
    private async Task OpenPausedAsync()
    {
        await _viewModel.OpenCommand.ExecuteAsync(TestMedia.WriteToneWav(_folder, "ten-seconds.wav", 48000, 10 * 48000));
        UiWaitUntil(() => _viewModel.PlayerBar.IsPlaying, "playing");
        _player.Pause();
        UiWaitUntil(() => _player.Current.State == PlayerState.Paused && !_viewModel.PlayerBar.IsPlaying, "paused");
    }

    [AvaloniaTheory]
    [InlineData(HostOs.Windows)]
    [InlineData(HostOs.Linux)]
    public void On_Windows_and_Linux_the_menu_button_opens_the_quick_menu(HostOs os)
    {
        var window = ShowWindow(os);
        var button = Part<Button>(window, "MenuButton");
        var flyout = Assert.IsAssignableFrom<MenuFlyout>(button.Flyout);

        Click(window, button);

        Assert.True(flyout.IsOpen);
        // The other items wait for their features.
        var items = window.GetVisualDescendants().OfType<MenuItem>().ToList();
        Assert.Equal(["Edit Preferences", "Theme"], items.Select(i => i.Header));
        var preferences = items[0];
        Assert.Equal(new KeyGesture(Key.O, KeyModifiers.Control), preferences.InputGesture);
        Assert.Equal("Quick menu", ToolTip.GetTip(button));
        window.Close();
    }

    [AvaloniaFact]
    public void Picking_a_theme_in_the_quick_menu_sets_the_theme_mode_and_ticks_it()
    {
        var window = ShowWindow(HostOs.Windows);
        var button = Part<Button>(window, "MenuButton");
        Click(window, button);
        var theme = ((MenuFlyout)button.Flyout!).Items.OfType<MenuItem>().Single(i => (string?)i.Header == "Theme");
        Assert.Equal(["Kitara Light", "Kitara Dark", "Follow system"], theme.Items.OfType<MenuItem>().Select(i => i.Header));
        Assert.Equal([true, false, false], theme.Items.OfType<MenuItem>().Select(i => i.IsChecked));

        Click(theme.Items.OfType<MenuItem>().Single(i => (string?)i.Header == "Kitara Dark"));

        Assert.Equal(ThemeMode.KitaraDark, _settings.Get(ThemeSettings.Mode));
        button.Flyout!.Hide();
        Click(window, button);
        theme = ((MenuFlyout)button.Flyout!).Items.OfType<MenuItem>().Single(i => (string?)i.Header == "Theme");
        Assert.Equal([false, true, false], theme.Items.OfType<MenuItem>().Select(i => i.IsChecked));
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(HostOs.Windows)]
    [InlineData(HostOs.Linux)]
    public void On_Windows_and_Linux_the_title_button_opens_the_main_menu(HostOs os)
    {
        var window = ShowWindow(os);
        var button = Part<Button>(window, "TitleButton");
        var flyout = Assert.IsAssignableFrom<MenuFlyout>(button.Flyout);
        Assert.Equal("Kitara", Assert.Single(button.GetVisualDescendants().OfType<TextBlock>()).Text);
        Assert.Equal("Main menu", ToolTip.GetTip(button));

        Click(window, button);

        Assert.True(flyout.IsOpen);
        Assert.Equal(["File", "Edit", "View", "Controls"], flyout.Items.OfType<MenuItem>().Select(i => i.Header));
        // Shown, not only built: the headless popup sits in the window's overlay layer.
        Assert.Equal(["File", "Edit", "View", "Controls"], window.GetVisualDescendants().OfType<MenuItem>().Select(i => i.Header));
        var file = flyout.Items.OfType<MenuItem>().First();
        Assert.Equal(["Open Stream…", "Add Files to Library…", "Scan Folders for New Files…", "Exit"],
            file.Items.OfType<MenuItem>().Select(i => i.Header));
        Assert.Equal(new KeyGesture(Key.Insert), file.Items.OfType<MenuItem>().Single(i => (string?)i.Header == "Scan Folders for New Files…").InputGesture);
        Assert.Null(NativeMenu.GetMenu(window));
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("MenuButton")]
    [InlineData("TitleButton")]
    public void A_pressed_menu_button_keeps_its_size_so_its_menu_opens_at_the_same_place_every_time(string name)
    {
        var window = ShowWindow(HostOs.Windows);
        var button = Part<Button>(window, name);
        var centre = CentreOf(window, button);

        window.MouseDown(centre, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

        Assert.True(button.IsPressed);
        Assert.True(button.RenderTransform is null || button.RenderTransform.Value.IsIdentity, $"{name} is drawn at {button.RenderTransform?.Value}");
        window.MouseUp(centre, MouseButton.Left);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_title_button_stays_flat_like_the_menu_button_under_the_pointer(bool pressed)
    {
        var menuFace = FaceUnderPointer("MenuButton", pressed);
        var titleFace = FaceUnderPointer("TitleButton", pressed);

        Assert.Equal(Colors.Transparent, menuFace);
        Assert.Equal(menuFace, titleFace);
    }

    private Color FaceUnderPointer(string buttonName, bool pressed)
    {
        var window = ShowWindow(HostOs.Windows);
        var button = Part<Button>(window, buttonName);
        var face = button.GetVisualDescendants().OfType<ContentPresenter>().First();
        var centre = CentreOf(window, button);

        window.MouseMove(centre);
        if (pressed)
            window.MouseDown(centre, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

        Assert.True(pressed ? button.IsPressed : button.IsPointerOver);
        var colour = Assert.IsAssignableFrom<ISolidColorBrush>(face.Background).Color;
        window.Close();
        return colour;
    }

    [AvaloniaFact]
    public void Tab_moves_the_keyboard_focus_from_the_menu_button_to_the_title_button_and_enter_opens_the_main_menu()
    {
        var window = ShowWindow(HostOs.Windows);
        var menuButton = Part<Button>(window, "MenuButton");
        var titleButton = Part<Button>(window, "TitleButton");
        menuButton.Focus(NavigationMethod.Tab);

        Press(window, Key.Tab);

        Assert.True(titleButton.IsFocused);
        Press(window, Key.Enter);
        Assert.True(titleButton.Flyout!.IsOpen);
        window.Close();
    }

    [AvaloniaFact]
    public void On_macOS_there_is_no_menu_button_or_title_button_and_the_window_carries_the_global_menu()
    {
        var window = ShowWindow(HostOs.MacOS);

        Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), b => b.Name is "MenuButton" or "TitleButton");
        var menu = NativeMenu.GetMenu(window)!;
        var top = menu.Items.OfType<NativeMenuItem>().ToList();
        Assert.Equal(["File", "Edit", "View", "Controls"], top.Select(i => i.Header));
        var stop = top[3].Menu!.Items.OfType<NativeMenuItem>().Single(i => i.Header == "Stop");
        Assert.Equal(new KeyGesture(Key.S, KeyModifiers.Meta), stop.Gesture);
        window.Close();
    }

    [AvaloniaFact]
    public void On_macOS_a_changed_hotkey_updates_the_global_menu_in_place()
    {
        // The native menu bar can update only the menu it was first given: setting a new one
        // throws and ends Kitara, so the window keeps one menu and replaces its items.
        var window = ShowWindow(HostOs.MacOS);
        var menu = NativeMenu.GetMenu(window)!;

        _settings.Set(HotkeySettings.Keys, [new StoredHotkey("PlaybackStop", "Cmd+Shift+S", false)]);
        Dispatcher.UIThread.RunJobs();

        Assert.Same(menu, NativeMenu.GetMenu(window));
        var controls = menu.Items.OfType<NativeMenuItem>().Single(i => i.Header == "Controls");
        var stop = controls.Menu!.Items.OfType<NativeMenuItem>().Single(i => i.Header == "Stop");
        Assert.Equal(new KeyGesture(Key.S, KeyModifiers.Meta | KeyModifiers.Shift), stop.Gesture);
        window.Close();
    }

    [AvaloniaFact]
    public void The_macOS_application_menu_holds_preferences_once_it_has_a_handler_and_never_about()
    {
        var commands = new CommandDispatcher();
        Assert.Empty(MacApplicationMenu.Build(commands).Items);

        commands.Register("EditPreferences", () => { });
        var preferences = Assert.IsType<NativeMenuItem>(Assert.Single(MacApplicationMenu.Build(commands).Items));

        Assert.Equal("Preferences…", preferences.Header);
        Assert.Equal(new KeyGesture(Key.OemComma, KeyModifiers.Meta), preferences.Gesture);
    }

    [AvaloniaFact]
    public void Exit_from_the_file_menu_asks_the_application_to_exit()
    {
        var window = ShowWindow(HostOs.Windows);
        var button = Part<Button>(window, "TitleButton");
        Click(window, button);
        var file = ((MenuFlyout)button.Flyout!).Items.OfType<MenuItem>().First();

        Click(file.Items.OfType<MenuItem>().Single(i => (string?)i.Header == "Exit"));

        Assert.Equal(["exit"], _exit.Calls);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Ctrl_or_cmd_p_plays_and_pauses_and_ctrl_or_cmd_s_stops_even_with_a_button_focused()
    {
        var window = ShowWindow();
        await OpenPausedAsync();
        Part<Button>(window, "StopButton").Focus();

        Press(window, Key.P, Command);
        UiWaitUntil(() => _player.Current.State == PlayerState.Playing, "playing after Ctrl/Cmd+P");
        Press(window, Key.P, Command);
        UiWaitUntil(() => _player.Current.State == PlayerState.Paused, "paused after Ctrl/Cmd+P");
        Press(window, Key.S, Command);
        UiWaitUntil(() => _player.Current.State == PlayerState.Stopped, "stopped after Ctrl/Cmd+S");
        window.Close();
    }

    [AvaloniaFact]
    public async Task Space_has_no_binding()
    {
        var window = ShowWindow();
        await OpenPausedAsync();
        Part<Control>(window, "TrackList").Focus();
        Press(window, Key.Space);
        Thread.Sleep(100);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(PlayerState.Paused, _player.Current.State);
        window.Close();
    }

    [AvaloniaFact]
    public void Insert_scans_the_picked_folder()
    {
        TaggedMedia.Mp3(_music, "a.mp3", new TestTags(Title: "Alpha", Artist: "Artist"));
        _pickers.Folder = _music;
        var window = ShowWindow();

        Press(window, Key.Insert);

        UiWaitUntil(() => _viewModel.TrackList.Rows.Count == 1, "the picked folder's track is listed");
        Assert.Single(_pickers.FolderDialogs);
        Assert.Equal(PlayerState.NoFile, _player.Current.State);
        window.Close();
    }

    private static PreferencesWindow? OpenedPreferences(Window window) => window.OwnedWindows.OfType<PreferencesWindow>().SingleOrDefault();

    [AvaloniaFact]
    public void Ctrl_or_cmd_o_opens_preferences_on_the_general_tab()
    {
        var window = ShowWindow();

        Press(window, Key.O, Command);

        var preferences = OpenedPreferences(window);
        Assert.NotNull(preferences);
        Assert.Equal(PreferencesTab.General, preferences.SelectedTab);
        Assert.Empty(_pickers.OpenFileDialogs);
        preferences.Close();
        window.Close();
    }

    [AvaloniaFact]
    public void Ctrl_or_cmd_shift_o_has_no_binding()
    {
        var window = ShowWindow();

        Press(window, Key.O, Command | RawInputModifiers.Shift);

        Assert.Null(OpenedPreferences(window));
        Assert.Empty(_pickers.OpenFileDialogs);
        Assert.Empty(_pickers.FolderDialogs);
        window.Close();
    }

    [AvaloniaFact]
    public void Edit_preferences_in_the_edit_menu_opens_preferences()
    {
        var window = ShowWindow(HostOs.Windows);

        MainMenuDriver.Click(window, "Edit", "Edit Preferences");

        var preferences = OpenedPreferences(window);
        Assert.NotNull(preferences);
        preferences.Close();
        window.Close();
    }

    [AvaloniaFact]
    public void The_macOS_application_menu_of_the_main_window_holds_preferences()
    {
        var window = ShowWindow(HostOs.MacOS);

        var item = Assert.IsType<NativeMenuItem>(Assert.Single(MacApplicationMenu.Build(window.Commands).Items));

        Assert.Equal("Preferences…", item.Header);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Ctrl_or_cmd_a_selects_every_track_even_when_the_list_does_not_have_focus()
    {
        var window = ShowWindow();
        var list = await FillAsync(window, 3);
        Part<Button>(window, "StopButton").Focus();

        Press(window, Key.A, Command);

        Assert.All(Enumerable.Range(0, 3), row => Assert.True(list.IsSelected(row), $"row {row}"));
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_text_box_keeps_the_keys_it_consumes()
    {
        var window = ShowWindow();
        var list = await FillAsync(window, 2);
        var box = new TextBox { Text = "abc" };
        Part<Panel>(window, "Frame").Children.Add(box);
        Dispatcher.UIThread.RunJobs();
        box.Focus();
        // Tunnels after the window's hotkey handler, so it sees the key only if no hotkey took it.
        var boxGotKey = false;
        box.AddHandler(InputElement.KeyDownEvent, (_, e) => boxGotKey |= e.Key == Key.A, RoutingStrategies.Tunnel);

        Press(window, Key.A, Command);

        Assert.True(boxGotKey);
        Assert.False(list.IsSelected(0));
        // The headless platform gives text boxes Ctrl gestures on every OS, so on macOS Cmd+A
        // reaches the box but does not select there; a real Mac binds select-all to Cmd+A.
        if (Host.Os != HostOs.MacOS) Assert.Equal("abc", box.SelectedText);

        // A key the text box does not consume still runs its command.
        await OpenPausedAsync();
        box.Focus();
        Press(window, Key.P, Command);
        UiWaitUntil(() => _player.Current.State == PlayerState.Playing, "playing after Ctrl/Cmd+P in a text box");
        window.Close();
    }

    // The symbol is what Avalonia gives for the key: on Windows, with Ctrl and Alt down, the character that Windows makes of it
    // or the accent of a dead key, else none.
    [AvaloniaTheory]
    [InlineData(HostOs.Windows, "Ctrl+Alt+Q", "@")] // AltGr+Q on a German keyboard
    [InlineData(HostOs.Windows, "Ctrl+Alt+Shift+Minus", "\u2014")]
    [InlineData(HostOs.Windows, "Ctrl+Alt+2", "~")] // AltGr+2 on a French keyboard, a dead key
    [InlineData(HostOs.MacOS, "Alt+V", "√")]
    [InlineData(HostOs.Linux, "S", "s")]
    [InlineData(HostOs.Linux, "Shift+NumPadPlus", "+")]
    [InlineData(HostOs.Linux, "Space", " ")]
    public void Every_character_can_be_typed_in_a_text_box(HostOs os, string keys, string symbol) =>
        AssertHotkeyInATextBox(os, keys, symbol, runs: false);

    [AvaloniaTheory]
    [InlineData(HostOs.Windows, "Ctrl+Alt+V", null)] // on a US keyboard
    [InlineData(HostOs.Windows, "Ctrl+Alt+0", null)]
    [InlineData(HostOs.Windows, "Ctrl+Alt+Enter", "\r")]
    [InlineData(HostOs.Linux, "Ctrl+Alt+V", "v")] // AltGr is a modifier of its own there
    public void A_combination_that_types_nothing_runs_in_a_text_box(HostOs os, string keys, string? symbol) =>
        AssertHotkeyInATextBox(os, keys, symbol, runs: true);

    private void AssertHotkeyInATextBox(HostOs os, string keys, string? symbol, bool runs)
    {
        _settings.Set(HotkeySettings.Keys, [new StoredHotkey("PlaybackStop", keys, false)]);
        var hotkey = Hotkey.Parse(keys);
        var window = ShowWindow(os);
        var box = new TextBox();
        Part<Panel>(window, "Frame").Children.Add(box);
        Dispatcher.UIThread.RunJobs();
        var ran = new List<string>();
        window.Commands.Ran += (_, name) => ran.Add(name);

        // An unhandled key-down is what lets the character through.
        bool IsTaken()
        {
            var down = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = hotkey.Key, KeyModifiers = hotkey.Modifiers, KeySymbol = symbol, Source = box };
            box.RaiseEvent(down);
            Dispatcher.UIThread.RunJobs();
            return down.Handled;
        }

        box.Focus();
        Assert.Equal(runs, IsTaken());
        Assert.Equal(runs ? 1 : 0, ran.Count);

        ran.Clear();
        Assert.True(Part<Button>(window, "VolumeButton").Focus());
        Assert.True(IsTaken());
        Assert.Equal(["PlaybackStop"], ran);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Hotkeys_fire_only_while_the_window_is_active()
    {
        var window = ShowWindow();
        await OpenPausedAsync();
        // The headless platform deactivates a window only when it is hidden.
        window.Hide();
        Dispatcher.UIThread.RunJobs();
        Assert.False(window.IsActive);

        Press(window, Key.P, Command);
        Thread.Sleep(100);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(PlayerState.Paused, _player.Current.State);

        window.Show();
        window.Activate();
        Dispatcher.UIThread.RunJobs();
        Press(window, Key.P, Command);
        UiWaitUntil(() => _player.Current.State == PlayerState.Playing, "playing once the window is active again");
        window.Close();
    }

    [AvaloniaFact]
    public void Each_default_hotkey_whose_command_has_a_handler_runs_that_command()
    {
        var window = ShowWindow();
        var ran = new List<string>();
        window.Commands.Ran += (_, name) => ran.Add(name);
        var bound = DefaultHotkeys.For(window.HostOs)
            .Where(b => b.Hotkey.Mouse == MouseButton.None && window.Commands.IsVisible(b.Command))
            .ToList();
        Assert.Equal(["FileScanNewMedia", "EditSelectAll", "EditPreferences", "MultiMediaNext", "MultiMediaPlayPause", "MultiMediaPrevious", "MultiMediaStop",
                "PlaybackPlayNow", "PlaybackNextTrack", "PlaybackVolumeMute", "PlaybackVolumeUp", "PlaybackVolumeDown", "PlaybackPlayLast", "PlaybackPlayNext", "PlaybackPlayPause", "PlaybackPreviousTrack", "PlaybackStop"], bound.Select(b => b.Command));
        // Preferences last: its dialog takes the keyboard from the main window.
        bound = [.. bound.OrderBy(b => b.Command == "EditPreferences")];

        foreach (var binding in bound)
        {
            var modifiers = (RawInputModifiers)(int)binding.Hotkey.Modifiers;
            Press(window, binding.Hotkey.Key, modifiers);
        }

        Assert.Equal(bound.Select(b => b.Command), ran);
        OpenedPreferences(window)?.Close();
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("PlaybackSkipForward", 5)]
    [InlineData("PlaybackMediumSkipForward", 20)]
    [InlineData("PlaybackLargeSkipForward", 60)]
    public async Task The_skip_forward_commands_move_on_by_their_step(string command, int seconds)
    {
        var window = ShowWindow();
        await _viewModel.OpenCommand.ExecuteAsync(TestMedia.WriteToneWav(_folder, "long.wav", 8000, 120 * 8000));
        UiWaitUntil(() => _viewModel.PlayerBar.IsPlaying, "playing");
        _player.Pause();
        UiWaitUntil(() => _player.Current.State == PlayerState.Paused, "paused");

        Assert.True(await window.Commands.RunAsync(command));

        UiWaitUntil(() => Math.Abs(_player.Current.Position.TotalSeconds - seconds) < 0.5, $"at {seconds} s");
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("PlaybackSkipBack", 5)]
    [InlineData("PlaybackMediumSkipBack", 20)]
    [InlineData("PlaybackLargeSkipBack", 60)]
    public async Task The_skip_back_commands_go_back_by_their_step_and_stop_at_the_start(string command, int seconds)
    {
        var window = ShowWindow();
        await _viewModel.OpenCommand.ExecuteAsync(TestMedia.WriteToneWav(_folder, "long.wav", 8000, 120 * 8000));
        UiWaitUntil(() => _viewModel.PlayerBar.IsPlaying, "playing");
        _player.Pause();
        _player.Seek(TimeSpan.FromSeconds(70));
        // In Now Playing, which the Commands go by; it hears of a change after the player.
        UiWaitUntil(() => _nowPlaying.Current.State == PlayerState.Paused && Math.Abs(_nowPlaying.Current.Position.TotalSeconds - 70) < 0.5, "paused at 70 s");

        await window.Commands.RunAsync(command);
        UiWaitUntil(() => Math.Abs(_nowPlaying.Current.Position.TotalSeconds - (70 - seconds)) < 0.5, $"at {70 - seconds} s");

        _player.Seek(TimeSpan.FromSeconds(2));
        UiWaitUntil(() => Math.Abs(_nowPlaying.Current.Position.TotalSeconds - 2) < 0.5, "at 2 s");
        await window.Commands.RunAsync(command);
        UiWaitUntil(() => _nowPlaying.Current.Position < TimeSpan.FromSeconds(0.5), "at the start");
        window.Close();
    }

    [AvaloniaFact]
    public async Task Minimise_minimises_and_again_restores()
    {
        var window = ShowWindow();

        await window.Commands.RunAsync("ViewApplicationMinimise");
        Assert.Equal(WindowState.Minimized, window.WindowState);
        await window.Commands.RunAsync("ViewApplicationMinimise");
        Assert.Equal(WindowState.Normal, window.WindowState);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Restart_asks_the_application_to_restart()
    {
        var window = ShowWindow();

        await window.Commands.RunAsync("GeneralRestart");

        Assert.Equal(["restart"], _exit.Calls);
        window.Close();
    }

    [AvaloniaFact]
    public void Exactly_this_milestones_commands_have_handlers()
    {
        var window = ShowWindow();

        Assert.Equal(
            [
                "EditSelectAll", "EditPreferences", "FileScanNewMedia", "FileOpenUrl", "GeneralGotoNowPlayingTrack", "GeneralRestart", "GeneralExitApplication",
                "MultiMediaNext", "MultiMediaPlayPause", "MultiMediaPrevious", "MultiMediaStop",
                "NowPlayingListClear", "NowPlayingListClearBefore",
                "PlaybackNextTrack", "PlaybackJumpToRandom", "PlaybackNextAlbum", "PlaybackPlayPause", "PlaybackPreviousTrack", "PlaybackPreviousAlbum",
                "PlaybackSkipBack", "PlaybackSkipForward", "PlaybackMediumSkipBack",
                "PlaybackMediumSkipForward", "PlaybackLargeSkipBack", "PlaybackLargeSkipForward", "PlaybackStop", "PlaybackStopAfterCurrent",
                "PlaybackPlayNow", "PlaybackPlayAlbumNow", "PlaybackPlayNext", "PlaybackPlayLast", "PlaybackToggleSkip", "PlaybackPlayAllShuffled", "PlaybackPlayAllInPanelShuffled", "GeneralToggleShuffle", "GeneralToggleRepeatMode",
                "PlaybackVolumeMute", "PlaybackVolumeDown", "PlaybackVolumeUp", "GeneralToggleEqualiser",
                "ViewApplicationMinimise", "ViewEqualiser", "ViewToggleShowHeaderBar", "ViewToggleShowUpcomingTracks", "GeneralSelectVolume", "ViewToolbarSeparator",
            ],
            window.Commands.Visible.Select(c => c.Name));
        window.Close();
    }

    private async Task<TrackListView> FillAsync(Window window, int count)
    {
        for (var i = 0; i < count; i++) TaggedMedia.Mp3(_music, $"{i}.mp3", new TestTags(Title: $"Song {i}", Artist: "Artist"));
        await AddMusicAsync(count);
        return Part<TrackListView>(window, "TrackList");
    }
}
