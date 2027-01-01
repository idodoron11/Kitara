using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.App.Commands;
using Kitara.App.Features.Equaliser;
using Kitara.App.Features.Preferences;
using Kitara.App.Frame;
using Kitara.Audio;
using Kitara.Audio.Tests;
using Kitara.Platform;
using Kitara.Playback;
using Kitara.Settings;

namespace Kitara.App.Tests.Features;

/// <summary>The equaliser from the main window: its own window, the <b>Commands</b> and menu items, and what is then heard.</summary>
public sealed partial class EqualiserTests : MainWindowTestBase
{
    private static EqualiserWindow? OpenedIn(Window window) => window.OwnedWindows.OfType<EqualiserWindow>().SingleOrDefault();

    private static async Task<EqualiserWindow> ShowEqualiserAsync(MainWindow window)
    {
        Assert.True(await window.Commands.RunAsync("ViewEqualiser"));
        Dispatcher.UIThread.RunJobs();
        return OpenedIn(window)!;
    }

    private static CheckBox Switch(EqualiserWindow equaliser) => Part<CheckBox>(equaliser, "EqualiserOn");

    private static ComboBox Picker(EqualiserWindow equaliser) => Part<ComboBox>(equaliser, "PresetPicker");

    private static void Choose(EqualiserWindow equaliser, string preset)
    {
        var picker = Picker(equaliser);
        picker.SelectedItem = picker.Items.OfType<EqualiserViewModel.Choice>().Single(c => c.Label == preset);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>The band sliders, from the lowest band up.</summary>
    private static IReadOnlyList<Slider> Bands(EqualiserWindow equaliser) => [.. Part<ItemsControl>(equaliser, "Bands").GetVisualDescendants().OfType<Slider>()];

    // ------------------------------------------------------------------ the window

    [AvaloniaFact]
    public async Task The_command_opens_one_window_beside_the_main_window_and_brings_it_to_the_front_again()
    {
        var window = ShowWindow();
        var equaliser = await ShowEqualiserAsync(window);
        Assert.True(equaliser.IsVisible);
        Assert.False(equaliser.IsDialog);

        // The main window still works beside it.
        window.Activate();
        await window.Commands.RunAsync("PlaybackVolumeDown");
        Click(window, Part<Button>(window, "VolumeButton"));
        Assert.NotNull(TopLevel.GetTopLevel(VolumePopup(window)));

        var activated = 0;
        equaliser.Activated += (_, _) => activated++;
        equaliser.WindowState = WindowState.Minimized;
        Assert.Same(equaliser, await ShowEqualiserAsync(window));
        Assert.Equal(1, activated);
        Assert.Equal(WindowState.Normal, equaliser.WindowState);

        equaliser.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(OpenedIn(window));
        var another = await ShowEqualiserAsync(window);
        Assert.NotSame(equaliser, another);

        window.Close();
        Assert.False(another.IsVisible);
    }

    [AvaloniaFact]
    public void The_controls_menu_and_the_player_tab_open_it_too()
    {
        var window = ShowWindow(HostOs.Windows, sections: w => [new SoundEffectsSection(w.Commands)]);
        var controls = MainMenu.Tree.Single(m => m.Label == "Controls").Items.ToList();
        Assert.Equal("ViewEqualiser", controls[controls.FindIndex(i => i.Target == "GeneralToggleEqualiser") + 1].Target);

        Click(MainMenuDriver.Find(window, "Controls", "Show Equaliser"));
        Dispatcher.UIThread.RunJobs();
        OpenedIn(window)!.Close();

        var preferences = OpenPreferences(window);
        Click(Part<Button>(preferences, "EqualiserButton"));
        Dispatcher.UIThread.RunJobs();
        var equaliser = OpenedIn(window)!;
        preferences.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.True(equaliser.IsVisible); // it doesn't close with the dialog
        window.Close();
    }

    [AvaloniaFact]
    public async Task It_opens_where_it_was()
    {
        var window = ShowWindow();
        var equaliser = await ShowEqualiserAsync(window);
        equaliser.Position = new Avalonia.PixelPoint(120, 90);
        equaliser.Close();

        Assert.Equal(new Avalonia.PixelPoint(120, 90), (await ShowEqualiserAsync(window)).Position);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Hotkeys_work_in_it()
    {
        var window = ShowWindow(HostOs.Windows);
        var equaliser = await ShowEqualiserAsync(window);
        var ran = new List<string>();
        window.Commands.Ran += (_, name) => ran.Add(name);

        equaliser.KeyPress(Key.S, RawInputModifiers.Control, PhysicalKey.None, null);

        Assert.Equal(["PlaybackStop"], ran);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task With_the_preset_list_focused_hotkeys_with_modifiers_run_and_the_list_keeps_its_own_keys(bool isOpen)
    {
        _settings.Set(EqualiserSettings.Preset, "Rock");
        var window = ShowWindow(HostOs.Windows);
        var equaliser = await ShowEqualiserAsync(window);
        var picker = Picker(equaliser);
        picker.Focus();
        picker.IsDropDownOpen = isOpen;
        Dispatcher.UIThread.RunJobs();
        var ran = new List<string>();
        window.Commands.Ran += (_, name) => ran.Add(name);

        Press(equaliser, Key.Up, RawInputModifiers.Control | RawInputModifiers.Alt);
        Press(equaliser, Key.Down, RawInputModifiers.Control | RawInputModifiers.Alt);
        Press(equaliser, Key.Enter, RawInputModifiers.Control);

        Assert.Equal(["PlaybackVolumeUp", "PlaybackVolumeDown", "PlaybackPlayLast"], ran);
        Assert.Equal((isOpen, "Rock"), (picker.IsDropDownOpen, _settings.Get(EqualiserSettings.Preset)));

        // Keys without them are the list's, also when a hotkey has them.
        ran.Clear();
        _settings.Set(HotkeySettings.Keys, [new StoredHotkey("PlaybackStop", "Down", false)]);
        Press(equaliser, Key.Down);
        if (isOpen) Press(equaliser, Key.Enter);
        Assert.Equal("Ska", _settings.Get(EqualiserSettings.Preset));
        picker.IsDropDownOpen = true;
        Dispatcher.UIThread.RunJobs();
        Press(equaliser, Key.Escape);
        Assert.False(picker.IsDropDownOpen);
        Assert.True(equaliser.IsVisible);
        Assert.Empty(ran);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Typing_in_the_open_preset_list_finds_a_preset()
    {
        var window = ShowWindow();
        var equaliser = await ShowEqualiserAsync(window);
        var picker = Picker(equaliser);
        picker.Focus();
        picker.IsDropDownOpen = true;
        Dispatcher.UIThread.RunJobs();

        equaliser.KeyTextInput("J");
        Press(equaliser, Key.Enter);

        Assert.Equal("Jazz", _settings.Get(EqualiserSettings.Preset));
        window.Close();
    }

    // ------------------------------------------------------------------ on and off

    [AvaloniaFact]
    public async Task The_switch_the_command_and_the_menu_agree()
    {
        var window = ShowWindow(HostOs.Windows);
        var equaliser = await ShowEqualiserAsync(window);
        void AssertAllShow(bool on)
        {
            Dispatcher.UIThread.RunJobs();
            var item = MainMenuDriver.Find(window, "Controls", "Equaliser");
            Assert.Equal((MenuItemToggleType.CheckBox, on), (item.ToggleType, item.IsChecked));
            Part<Button>(window, "TitleButton").Flyout!.Hide();
            Assert.Equal((on, on), (Switch(equaliser).IsChecked, window.Commands.IsOn("GeneralToggleEqualiser")));
            Assert.Equal(on, _settings.Get(EqualiserSettings.IsOn));
        }

        AssertAllShow(false);
        Click(equaliser, Switch(equaliser));
        AssertAllShow(true);
        await window.Commands.RunAsync("GeneralToggleEqualiser");
        AssertAllShow(false);
        Click(MainMenuDriver.Find(window, "Controls", "Equaliser"));
        Part<Button>(window, "TitleButton").Flyout!.Hide();
        AssertAllShow(true);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_button_on_the_header_bar_and_the_macOS_menu_follow_the_switch()
    {
        _settings.Set(HeaderBarSettings.Buttons, [new HeaderButton("GeneralToggleEqualiser", "EQ off", "EQ on")]);
        var window = ShowWindow(HostOs.MacOS);
        NativeMenuItem Item() => NativeMenu.GetMenu(window)!.Items.OfType<NativeMenuItem>().Single(i => i.Header == "Controls")
            .Menu!.Items.OfType<NativeMenuItem>().Single(i => i.Header == "Equaliser");
        bool Shows(string caption) => window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == caption);
        Assert.True(!Item().IsChecked && Shows("EQ off"));
        var equaliser = await ShowEqualiserAsync(window);

        Click(equaliser, Switch(equaliser));
        Dispatcher.UIThread.RunJobs();

        Assert.True(Item().IsChecked && Shows("EQ on"));
        window.Close();
    }

    // ------------------------------------------------------------------ presets

    [AvaloniaFact]
    public async Task The_list_has_every_preset_and_the_sliders_show_the_chosen_one()
    {
        var window = ShowWindow();
        var equaliser = await ShowEqualiserAsync(window);
        Assert.Equal(
            [
                "Manual", "Auto-Select by Genre", "Acoustic", "Bass Booster", "Bass Reducer", "Classical", "Club", "Dance", "Deep", "Electronic", "Hip-Hop", "Jazz", "Latin", "Live", "Loudness", "Lounge",
                "Metal", "Piano", "Pop", "Reggae", "RnB", "Rock", "Ska", "Small Speakers", "Soft", "Soft Rock", "Spoken Word", "Techno", "Treble Booster", "Treble Reducer", "Vocal Booster",
            ],
            Picker(equaliser).Items.OfType<EqualiserViewModel.Choice>().Select(c => c.Label));
        Assert.Equal("Manual", ((EqualiserViewModel.Choice)Picker(equaliser).SelectedItem!).Label);
        Assert.All(Bands(equaliser), slider => Assert.Equal(0, slider.Value));

        Choose(equaliser, "Bass Booster");

        Assert.Equal([5, 4, 3, 2.1, 1.1, -0.4, -0.4, -0.4, -0.4, -0.4], Bands(equaliser).Select(s => s.Value));
        var preAmp = Part<Slider>(equaliser, "PreAmp");
        Assert.Equal(-6, preAmp.Value);
        Assert.Equal("Bass Booster", _settings.Get(EqualiserSettings.Preset)); // showing it is not moving it
        window.Close();
    }

    [AvaloniaFact]
    public async Task Its_controls_have_names_for_screen_readers_and_the_keyboard_reaches_them()
    {
        var window = ShowWindow();
        var equaliser = await ShowEqualiserAsync(window);
        static string NameOf(Control control) => ControlAutomationPeer.CreatePeerForElement(control).GetName() ?? "";

        Assert.Equal(
            ["31.25 Hz", "62.5 Hz", "125 Hz", "250 Hz", "500 Hz", "1 kHz", "2 kHz", "4 kHz", "8 kHz", "16 kHz"], Bands(equaliser).Select(NameOf));
        Assert.Equal(("Pre-amp", "Preset:", "Use the equaliser"), (NameOf(Part<Slider>(equaliser, "PreAmp")), NameOf(Picker(equaliser)), NameOf(Switch(equaliser))));

        void Press(Key key, PhysicalKey physical = PhysicalKey.None)
        {
            equaliser.KeyPress(key, RawInputModifiers.None, physical, null);
            equaliser.KeyRelease(key, RawInputModifiers.None, physical, null);
            Dispatcher.UIThread.RunJobs();
        }

        Press(Key.Tab);
        Assert.True(Switch(equaliser).IsFocused);
        Press(Key.Space, PhysicalKey.Space);
        Assert.True(_settings.Get(EqualiserSettings.IsOn));
        Press(Key.Tab);
        Assert.True(Picker(equaliser).IsFocused);
        Press(Key.Down);
        Assert.True(_settings.Get(EqualiserSettings.ByGenre));
        Press(Key.Down);
        Assert.Equal("Acoustic", _settings.Get(EqualiserSettings.Preset));
        Assert.Equal("Acoustic", ControlAutomationPeer.CreatePeerForElement(Picker(equaliser)).GetProvider<IValueProvider>()!.Value);
        window.Close();
    }

    [AvaloniaFact]
    public void The_curves_are_those_of_the_presets()
    {
        Assert.Equal(29, EqualiserPresets.BuiltIn.Count);
        IReadOnlyList<double> Of(string name) => _presets.All.Find(name)!.Curve.Gains;

        // Two of them, and two sums over all that a wrong figure anywhere would change.
        Assert.Equal([5.9, 4.8, 1.5, -1.8, -4.6, -1.1, 2.6, 5.5, 6.6, 7], Of("Rock"));
        Assert.Equal([-2.1, -3.3, -3.3, 0.9, 3.3, 3.3, 2.6, 1, -0.3, -2.1], Of("Vocal Booster"));
        var gains = EqualiserPresets.BuiltIn.SelectMany(p => p.Curve.Gains.Prepend(p.Curve.PreAmp)).ToList();
        Assert.Equal(260.7, gains.Sum(), 1e-9);
        Assert.Equal(43918.6, gains.Select((gain, i) => gain * (i + 1)).Sum(), 1e-6);
        Assert.Null(_presets.All.Find("rock"));
    }

    // ------------------------------------------------------------------ what is heard

    private const double Plain = 0.4; // the level in the file

    [AvaloniaFact]
    public async Task A_preset_is_heard_at_once_and_after_a_restart()
    {
        var path = TestMedia.WriteWav(_folder, "level.wav", 48000, 10 * 48000, _ => ((short)(Plain * short.MaxValue), (short)(Plain * short.MaxValue)));
        var window = ShowWindow();
        await _viewModel.OpenCommand.ExecuteAsync(path);
        UiWaitUntil(() => _viewModel.PlayerBar.IsPlaying, "playing");
        AssertHeard(Plain);
        var equaliser = await ShowEqualiserAsync(window);

        // A constant level tells the pre-amplifier: no band acts on it.
        Choose(equaliser, "Bass Booster");
        AssertHeard(Plain); // still off
        Click(equaliser, Switch(equaliser));
        AssertHeard(Plain * 0.501187); // −6 dB
        Choose(equaliser, "Rock");
        AssertHeard(Plain);
        Choose(equaliser, "Bass Booster");
        window.Close();
        ReopenSettings();

        AssertHeard(Plain * 0.501187);
        window = ShowWindow();
        equaliser = await ShowEqualiserAsync(window);
        Assert.True(Switch(equaliser).IsChecked);
        Assert.Equal("Bass Booster", ((EqualiserViewModel.Choice)Picker(equaliser).SelectedItem!).Label);
        window.Close();
    }

    private void AssertHeard(double level)
    {
        Take(24_000); // what still settles: the filters forget slowly
        Assert.All(Take(480), sample => Assert.Equal(level, sample, 1e-3));
    }

    private float[] Take(int frames)
    {
        var (samples, got) = (new float[frames * 2], 0);
        UiWaitUntil(() => (got += _capture.Drain(samples.AsSpan(got * 2))) == frames, "it is heard");
        return samples;
    }

    [AvaloniaTheory]
    [InlineData(null)]
    [InlineData("No such preset")]
    public void Without_a_preset_or_with_one_that_does_not_exist_the_curve_is_flat(string? name)
    {
        _settings.Set(EqualiserSettings.IsOn, true);
        _settings.Set(EqualiserSettings.Preset, name);

        var curve = EqualiserSettings.HeardIn(_settings, _presets)!.CurveFor(null);
        Assert.Equal(0, curve.PreAmp);
        Assert.All(curve.Gains, gain => Assert.Equal(0, gain));
        _settings.Set(EqualiserSettings.IsOn, false);
        Assert.Null(EqualiserSettings.HeardIn(_settings, _presets));
    }
}
