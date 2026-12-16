using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.App.Commands;
using Kitara.App.Features.Messages;
using Kitara.App.Features.Preferences;
using Kitara.App.Localisation;
using Kitara.Platform;
using Kitara.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests.Features;

/// <summary>
/// The <b>Hotkeys</b> the user sets, headless: the main window over a real settings store in a
/// temporary folder, and the Preferences dialog's Hotkeys tab over it. The window has no view
/// model, so its <b>Commands</b> run without effect; the tests watch which ones run.
/// </summary>
public sealed class HotkeysTabTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "kitara-hotkeys-" + Guid.NewGuid().ToString("N"));
    private SettingsStore _settings;
    private readonly List<string> _ran = [];
    private readonly List<MainWindow> _windows = [];

    public HotkeysTabTests()
    {
        _settings = SettingsStore.Open(_folder, NullLogger<SettingsStore>.Instance);
    }

    public void Dispose()
    {
        foreach (var window in _windows) window.Close();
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

    private static RawInputModifiers Command => Host.Os == HostOs.MacOS ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private static string CommandName => Host.Os == HostOs.MacOS ? "Cmd" : "Ctrl";

    private MainWindow ShowMainWindow(HostOs? os = null)
    {
        MainWindow window = null!;
        var languages = Languages.For(System.Globalization.CultureInfo.GetCultureInfo("en-GB"), pseudoLocaleListed: false);
        window = new MainWindow
        {
            HostOs = os ?? Host.Os,
            Width = 1280,
            Height = 800,
            Settings = _settings,
            Preferences = new PreferencesDialog(new PreferencesContext(_settings, new NoExit()), () => [new LanguageSection(languages), new HotkeysSection(window.Commands, window.HostOs)]),
        };
        window.Commands.Ran += (_, name) => _ran.Add(name);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        _windows.Add(window);
        return window;
    }

    private static void Press(Window window, Key key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, PhysicalKey.None, null);
        window.KeyRelease(key, modifiers, PhysicalKey.None, null);
        Dispatcher.UIThread.RunJobs();
    }

    private static void ClickMouse(Window window, MouseButton button)
    {
        var centre = new Point(window.Bounds.Width / 2, window.Bounds.Height / 2);
        window.MouseDown(centre, button);
        window.MouseUp(centre, button);
        Dispatcher.UIThread.RunJobs();
    }

    private static Hotkey Key(string text) => Hotkey.Parse(text.Replace("Cmd", CommandName, StringComparison.Ordinal));

    [AvaloniaFact]
    public void A_stored_key_runs_its_command_and_the_default_key_it_replaced_does_not()
    {
        _settings.Set(HotkeySettings.Keys, [new StoredHotkey("PlaybackPlayPause", Key("Cmd+Shift+P").ToString(), false)]);
        var window = ShowMainWindow();

        Press(window, Avalonia.Input.Key.P, Command);
        Assert.Empty(_ran);

        Press(window, Avalonia.Input.Key.P, Command | RawInputModifiers.Shift);
        Assert.Equal(["PlaybackPlayPause"], _ran);
    }

    [AvaloniaFact]
    public void A_stored_key_for_a_hidden_command_is_kept_and_stays_silent()
    {
        _settings.Set(HotkeySettings.Keys, [new StoredHotkey("ToolsRipCd", Key("Cmd+Shift+P").ToString(), true)]);
        var window = ShowMainWindow();

        Press(window, Avalonia.Input.Key.P, Command | RawInputModifiers.Shift);

        Assert.Empty(_ran);
        Assert.Equal([new StoredHotkey("ToolsRipCd", Key("Cmd+Shift+P").ToString(), true)], _settings.Get(HotkeySettings.Keys));
    }

    [AvaloniaFact]
    public void The_mouse_side_buttons_default_to_previous_and_next_track_and_run_their_command_once_it_has_a_handler()
    {
        Assert.Equal("PlaybackPreviousTrack", HotkeySettings.MouseXButton1.Default);
        Assert.Equal("PlaybackNextTrack", HotkeySettings.MouseXButton2.Default);
        var window = ShowMainWindow();

        ClickMouse(window, MouseButton.XButton1);
        Assert.Empty(_ran); // no handler yet

        window.Commands.Register("PlaybackPreviousTrack", () => { });
        window.Commands.Register("PlaybackNextTrack", () => { });
        ClickMouse(window, MouseButton.XButton1);
        ClickMouse(window, MouseButton.XButton2);
        _settings.Set(HotkeySettings.MouseXButton2, "PlaybackStop");
        ClickMouse(window, MouseButton.XButton2);

        Assert.Equal(["PlaybackPreviousTrack", "PlaybackNextTrack", "PlaybackStop"], _ran);
    }

    // The Hotkeys tab.

    private static PreferencesWindow OpenHotkeysTab(MainWindow window)
    {
        _ = window.Commands.RunAsync("EditPreferences");
        Dispatcher.UIThread.RunJobs();
        var preferences = window.OwnedWindows.OfType<PreferencesWindow>().Single();
        var tabs = Part<TabControl>(preferences, "Tabs");
        tabs.SelectedItem = tabs.Items.OfType<TabItem>().Single(t => (string?)t.Header == "Hotkeys");
        Dispatcher.UIThread.RunJobs();
        return preferences;
    }

    private static T Part<T>(Visual root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static ListBox List(PreferencesWindow preferences) => Part<ListBox>(preferences, "HotkeyList");

    private static IReadOnlyList<HotkeysSection.Row> Rows(PreferencesWindow preferences) => [.. List(preferences).Items.OfType<HotkeysSection.Row>()];

    private static string? KeyShown(PreferencesWindow preferences, string command) => Rows(preferences).Single(r => r.Command == command).Hotkey;

    private static void SelectAction(PreferencesWindow preferences, string command)
    {
        List(preferences).SelectedItem = Rows(preferences).Single(r => r.Command == command);
        Dispatcher.UIThread.RunJobs();
    }

    private static TextBox Capture(PreferencesWindow preferences) => Part<TextBox>(preferences, "HotkeyCapture");

    /// <summary>Presses a key combination in the capture box.</summary>
    private static void CaptureKey(PreferencesWindow preferences, Key key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        Capture(preferences).Focus();
        Dispatcher.UIThread.RunJobs();
        Press(preferences, key, modifiers);
    }

    private static string? Warning(PreferencesWindow preferences)
    {
        var warning = Part<TextBlock>(preferences, "HotkeyWarning");
        return warning.IsVisible ? warning.Text : null;
    }

    private static void Click(Button button)
    {
        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static MessageDialog? Prompt(Window window) => window.OwnedWindows.OfType<MessageDialog>().SingleOrDefault();

    private static void Answer(Window window, string button)
    {
        var prompt = Prompt(window) ?? throw new InvalidOperationException("No message is open.");
        Click(Part<Button>(prompt, button));
    }

    private static void Assign(PreferencesWindow preferences) => Click(Part<Button>(preferences, "AssignButton"));

    private static void Save(PreferencesWindow preferences) => Click(Part<Button>(preferences, "SaveButton"));

    private static string Shown(string keys) => Host.Os == HostOs.MacOS
        ? keys.Replace("Ctrl+Shift+", "⇧⌘", StringComparison.Ordinal).Replace("Ctrl+", "⌘", StringComparison.Ordinal)
        : keys;

    [AvaloniaFact]
    public void The_tab_lists_the_visible_assignable_commands_with_their_keys_and_the_search_filters_them()
    {
        var window = ShowMainWindow();
        window.Commands.Register("EditCut", () => { }); // has no action label, so it is never listed
        var preferences = OpenHotkeysTab(window);

        var rows = Rows(preferences);
        Assert.Equal(
            window.Commands.Visible.Where(c => c.IsAssignable).Select(c => c.Label).Order(StringComparer.CurrentCulture),
            rows.Select(r => r.Action));
        Assert.DoesNotContain(rows, r => r.Command is "EditCut" or "ToolsRipCd");
        Assert.Equal("Playback: Play/Pause", rows.Single(r => r.Command == "PlaybackPlayPause").Action);
        Assert.Equal(Shown("Ctrl+P"), KeyShown(preferences, "PlaybackPlayPause"));
        Assert.Equal(Shown("Ctrl+O"), KeyShown(preferences, "EditPreferences"));
        Assert.Equal("", KeyShown(preferences, "PlaybackSkipBack"));
        Assert.Equal(["Action", "Hotkey"], new[] { "HotkeyActionHeader", "HotkeyKeyHeader" }.Select(n => Part<TextBlock>(preferences, n).Text));

        Part<TextBox>(preferences, "HotkeySearch").Text = "playback: s";
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(["Playback: Stop"], Rows(preferences).Select(r => r.Action).Where(a => !a.Contains("Skip", StringComparison.Ordinal)));
        Assert.All(Rows(preferences), r => Assert.Contains("playback: s", r.Action, StringComparison.CurrentCultureIgnoreCase));
    }

    [AvaloniaFact]
    public void The_capture_box_warns_while_a_taken_key_is_typed_and_assign_needs_an_action()
    {
        var window = ShowMainWindow();
        var preferences = OpenHotkeysTab(window);

        CaptureKey(preferences, Avalonia.Input.Key.S, Command);
        Assert.Equal(Shown("Ctrl+S"), Capture(preferences).Text);
        Assert.Equal("This key is currently used for ‘Playback: Stop’", Warning(preferences));

        CaptureKey(preferences, Avalonia.Input.Key.K, Command | RawInputModifiers.Shift);
        Assert.Null(Warning(preferences));

        Assign(preferences);
        Assert.Equal("You need to select an action first.", Prompt(preferences)?.Text);
        Answer(preferences, "OkButton");
        Assert.Null(Prompt(preferences));
    }

    [AvaloniaFact]
    public void Assigning_a_taken_key_asks_first_and_no_changes_nothing()
    {
        var window = ShowMainWindow();
        var preferences = OpenHotkeysTab(window);
        SelectAction(preferences, "PlaybackPlayPause");
        CaptureKey(preferences, Avalonia.Input.Key.S, Command);

        Assign(preferences);
        Assert.Equal($"{Shown("Ctrl+S")} is used for ‘Playback: Stop’ - do you want to reassign it to ‘Playback: Play/Pause’?", Prompt(preferences)?.Text);
        Answer(preferences, "NoButton");

        Assert.Equal(Shown("Ctrl+S"), KeyShown(preferences, "PlaybackStop"));
        Assert.Equal(Shown("Ctrl+P"), KeyShown(preferences, "PlaybackPlayPause"));
        Save(preferences);
        Assert.Empty(_settings.Get(HotkeySettings.Keys));
    }

    [AvaloniaFact]
    public void Assigning_a_taken_key_and_answering_yes_moves_it_and_a_second_key_replaces_the_first()
    {
        var window = ShowMainWindow();
        var preferences = OpenHotkeysTab(window);
        SelectAction(preferences, "PlaybackPlayPause");
        CaptureKey(preferences, Avalonia.Input.Key.S, Command);
        Assign(preferences);
        Answer(preferences, "YesButton");

        Assert.Equal(Shown("Ctrl+S"), KeyShown(preferences, "PlaybackPlayPause"));
        Assert.Equal("", KeyShown(preferences, "PlaybackStop"));

        CaptureKey(preferences, Avalonia.Input.Key.K, Command | RawInputModifiers.Shift);
        Assign(preferences);
        Assert.Null(Prompt(preferences));
        Assert.Equal(Shown("Ctrl+Shift+K"), KeyShown(preferences, "PlaybackPlayPause"));

        Save(preferences);
        Assert.Equal(
            [new StoredHotkey("PlaybackPlayPause", Key("Cmd+Shift+K").ToString(), false), new StoredHotkey("PlaybackStop", null, false)],
            _settings.Get(HotkeySettings.Keys));
        Press(window, Avalonia.Input.Key.K, Command | RawInputModifiers.Shift);
        Press(window, Avalonia.Input.Key.S, Command);
        Assert.Equal(["EditPreferences", "PlaybackPlayPause"], _ran);
    }

    [AvaloniaTheory]
    [InlineData(HostOs.Windows, Avalonia.Input.Key.Escape, RawInputModifiers.None, "Escape")]
    [InlineData(HostOs.Windows, Avalonia.Input.Key.C, RawInputModifiers.Control, "Ctrl+C")]
    [InlineData(HostOs.Linux, Avalonia.Input.Key.Delete, RawInputModifiers.Control, "Ctrl+Delete")]
    [InlineData(HostOs.Windows, Avalonia.Input.Key.CapsLock, RawInputModifiers.None, "CapsLock")]
    [InlineData(HostOs.MacOS, Avalonia.Input.Key.Q, RawInputModifiers.Meta, "⌘Q")]
    [InlineData(HostOs.MacOS, Avalonia.Input.Key.V, RawInputModifiers.Meta, "⌘V")]
    [InlineData(HostOs.MacOS, Avalonia.Input.Key.OemComma, RawInputModifiers.Meta, "⌘,")]
    public void A_reserved_key_is_refused_and_nothing_is_assigned(HostOs os, Key key, RawInputModifiers modifiers, string shown)
    {
        var window = ShowMainWindow(os);
        var preferences = OpenHotkeysTab(window);
        SelectAction(preferences, "PlaybackSkipBack");

        CaptureKey(preferences, key, modifiers);
        Assert.Equal($"‘{shown}’ is a reserved key and cannot be used.", Prompt(preferences)?.Text);
        Answer(preferences, "OkButton");
        Assert.Equal("", Capture(preferences).Text);
        Assign(preferences);

        Assert.True(preferences.IsVisible); // Escape did not close the dialog
        Assert.Null(Prompt(preferences));
        Assert.Equal("", KeyShown(preferences, "PlaybackSkipBack"));
        Save(preferences);
        Assert.Empty(_settings.Get(HotkeySettings.Keys));
    }

    [AvaloniaFact]
    public void A_capture_of_modifiers_only_clears_on_key_up()
    {
        var window = ShowMainWindow();
        var preferences = OpenHotkeysTab(window);
        Capture(preferences).Focus();
        Dispatcher.UIThread.RunJobs();

        preferences.KeyPress(Avalonia.Input.Key.LeftShift, RawInputModifiers.Shift, PhysicalKey.None, null);
        Dispatcher.UIThread.RunJobs();
        Assert.NotEqual("", Capture(preferences).Text);
        preferences.KeyRelease(Avalonia.Input.Key.LeftShift, RawInputModifiers.None, PhysicalKey.None, null);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("", Capture(preferences).Text);
        SelectAction(preferences, "PlaybackSkipBack");
        Assign(preferences);
        Assert.Equal("", KeyShown(preferences, "PlaybackSkipBack"));
    }

    [AvaloniaFact]
    public void Delete_asks_before_removing_the_selected_hotkey()
    {
        var window = ShowMainWindow();
        var preferences = OpenHotkeysTab(window);
        SelectAction(preferences, "PlaybackStop");
        var delete = Part<Button>(preferences, "DeleteButton");

        Click(delete);
        Assert.Equal("Delete the selected hotkey?", Prompt(preferences)?.Text);
        Answer(preferences, "NoButton");
        Assert.Equal(Shown("Ctrl+S"), KeyShown(preferences, "PlaybackStop"));

        Click(delete);
        Answer(preferences, "YesButton");
        Assert.Equal("", KeyShown(preferences, "PlaybackStop"));
        Save(preferences);
        Assert.Equal([new StoredHotkey("PlaybackStop", null, false)], _settings.Get(HotkeySettings.Keys));
    }

    [AvaloniaFact]
    public void The_mouse_side_button_pickers_show_the_defaults_and_keep_a_choice()
    {
        var window = ShowMainWindow();
        var preferences = OpenHotkeysTab(window);
        var first = Part<ComboBox>(preferences, "MouseXButton1Picker");
        var second = Part<ComboBox>(preferences, "MouseXButton2Picker");

        Assert.Equal("Playback: Previous Track", first.SelectionBoxItem);
        Assert.Equal("Playback: Next Track", second.SelectionBoxItem);
        Assert.Equal("Actions for 5 button mouses:", Part<TextBlock>(preferences, "MouseButtonsLabel").Text);

        first.SelectedItem = "Playback: Stop";
        second.SelectedItem = Strings.HotkeysMouseNone;
        Dispatcher.UIThread.RunJobs();
        Save(preferences);

        Assert.Equal("PlaybackStop", _settings.Get(HotkeySettings.MouseXButton1));
        Assert.Equal("", _settings.Get(HotkeySettings.MouseXButton2));
    }

    [AvaloniaFact]
    public void The_preferences_file_holds_only_the_changed_keys_as_readable_gestures_by_command_name()
    {
        var window = ShowMainWindow(HostOs.Windows);
        var preferences = OpenHotkeysTab(window);
        SelectAction(preferences, "PlaybackPlayPause");
        Part<TextBox>(preferences, "HotkeyCapture").Focus();
        Press(preferences, Avalonia.Input.Key.K, RawInputModifiers.Control | RawInputModifiers.Alt);
        Assign(preferences);
        Save(preferences);
        _settings.Save();

        using var file = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(_folder, "preferences.json")));
        var keys = file.RootElement.GetProperty("hotkeys.keys");
        Assert.Equal("""[{"command":"PlaybackPlayPause","key":"Ctrl+Alt+K","global":false}]""", keys.GetRawText().Replace(" ", "", StringComparison.Ordinal).Replace("\r\n", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal));
        Assert.False(file.RootElement.TryGetProperty("hotkeys.mouse.xButton1", out _));
    }
}
