using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Kitara.App.Controls;
using Kitara.App.Features.Volume;
using Kitara.Audio.Tests;

namespace Kitara.App.Tests.Features;

/// <summary>
/// The volume from the main window: the player bar's button and its pop-up, the mouse wheel, the <b>Commands</b> and
/// their <b>Hotkeys</b>, measured at the capture output.
/// </summary>
public sealed class VolumeTests : MainWindowTestBase
{
    private const int Rate = 48000;

    private VolumeViewModel Volume => _viewModel.Volume;

    private Task PlayToneAsync() => _viewModel.OpenCommand.ExecuteAsync(TestMedia.WriteToneWav(_folder, "tone.wav", Rate, 30 * Rate));

    /// <summary>The level (RMS) of the next 100 ms after a change has had its 5 ms to settle.</summary>
    private double PlayedLevel()
    {
        Assert.Equal(Rate / 200, _capture.Drain(new float[Rate / 200 * 2]));
        var samples = new float[Rate / 10 * 2];
        Assert.Equal(Rate / 10, _capture.Drain(samples));
        return Math.Sqrt(samples.Average(sample => (double)sample * sample));
    }

    private static double Decibels(double level, double fullLevel) => 20 * Math.Log10(level / fullLevel);

    private static void Wheel(Window window, Control over, double turned)
    {
        var topLevel = TopLevel.GetTopLevel(over)!;
        topLevel.MouseWheel(over.TranslatePoint(new Point(over.Bounds.Width / 2, over.Bounds.Height / 2), topLevel)!.Value, new Vector(0, turned));
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>The controls of the open pop-up; it is a window of its own.</summary>
    private static (Slider Slider, Button Mute, TextBlock Text) Popup(Window window)
    {
        var content = VolumePopup(window);
        Assert.NotNull(TopLevel.GetTopLevel(content));
        return (Part<Slider>(content, "VolumeSlider"), Part<Button>(content, "MuteButton"), Part<TextBlock>(content, "VolumeText"));
    }

    private static void ClickInPopup(Control control, MouseButton button = MouseButton.Left)
    {
        var popup = TopLevel.GetTopLevel(control)!;
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), popup)!.Value;
        popup.MouseDown(point, button);
        popup.MouseUp(point, button);
        Dispatcher.UIThread.RunJobs();
    }

    private static bool IsPopupOpen(Window window) => Part<Button>(window, "VolumeButton").Flyout!.IsOpen;

    [AvaloniaFact]
    public void The_volume_button_opens_a_pop_up_whose_slider_and_mute_button_change_the_volume()
    {
        var window = ShowWindow();
        Click(window, Part<Button>(window, "VolumeButton"));
        var (slider, mute, text) = Popup(window);
        Assert.True(IsPopupOpen(window));
        Assert.Equal((100.0, "100%"), (slider.Value, text.Text));
        Assert.True(slider.IsFocused);

        slider.Value = 40;
        Assert.Equal(0.4, _settings.Get(VolumeSettings.Level));
        Assert.Equal("40%", text.Text);
        Assert.Equal("Volume (40%)", ToolTip.GetTip(Part<Button>(window, "VolumeButton")));

        ClickInPopup(mute);
        Assert.True(Volume.IsMuted);
        Assert.Equal((0.0, "0%"), (slider.Value, text.Text));
        Assert.Equal(("Volume (muted)", "Unmute"), (ToolTip.GetTip(Part<Button>(window, "VolumeButton")), ToolTip.GetTip(mute)));
        Assert.Equal((false, true), (Part<Icon>(window, "VolumeIcon").IsVisible, Part<Icon>(window, "VolumeMutedIcon").IsVisible));

        ClickInPopup(mute);
        Assert.False(Volume.IsMuted);
        Assert.Equal((40.0, "Mute"), (slider.Value, ToolTip.GetTip(mute)));
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_select_volume_command_opens_the_same_pop_up()
    {
        var window = ShowWindow();
        Assert.False(IsPopupOpen(window));
        Assert.True(await window.Commands.RunAsync("GeneralSelectVolume"));
        Dispatcher.UIThread.RunJobs();
        Assert.True(IsPopupOpen(window));
        window.Close();
    }

    [AvaloniaFact]
    public void The_wheel_over_the_button_and_over_the_open_pop_up_moves_the_volume_by_2_per_cent()
    {
        var window = ShowWindow();
        var button = Part<Button>(window, "VolumeButton");
        Wheel(window, button, 1);
        Assert.Equal(100, Volume.Percent); // no further
        Wheel(window, button, -1);
        Assert.Equal(98, Volume.Percent);
        Wheel(window, button, -2);
        Assert.Equal(94, Volume.Percent);

        // A touchpad turns in small parts; turning back starts anew.
        foreach (var part in new[] { 0.75, -0.5, 0.75 }) Wheel(window, button, part);
        Assert.Equal(94, Volume.Percent);
        Wheel(window, button, 0.25);
        Assert.Equal(96, Volume.Percent);

        Click(window, button);
        Wheel(window, Popup(window).Slider, 1);
        Assert.Equal(98, Volume.Percent);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_volume_commands_step_by_2_per_cent_within_0_and_100_and_set_a_level()
    {
        var window = ShowWindow();
        await window.Commands.RunAsync("PlaybackVolumeUp");
        Assert.Equal(1.0, _settings.Get(VolumeSettings.Level));
        for (var i = 1; i <= 50; i++)
        {
            await window.Commands.RunAsync("PlaybackVolumeDown");
            Assert.Equal((100 - (2 * i)) / 100.0, _settings.Get(VolumeSettings.Level));
        }

        await window.Commands.RunAsync("PlaybackVolumeDown");
        Assert.Equal(0.0, _settings.Get(VolumeSettings.Level));
        Assert.False(Volume.IsMuted);
        await window.Commands.RunAsync("PlaybackVolumeUp");
        Assert.Equal(0.02, _settings.Get(VolumeSettings.Level));

        Assert.True(window.Commands.Run("PlaybackVolumeGoto", 0.7));
        Assert.Equal(0.7, _settings.Get(VolumeSettings.Level));
        window.Commands.Run("PlaybackVolumeGoto", 1.5);
        Assert.Equal(1.0, _settings.Get(VolumeSettings.Level));
        window.Close();
    }

    [AvaloniaFact]
    public void The_default_hotkeys_change_the_volume_also_while_the_pop_up_is_open()
    {
        var window = ShowWindow();
        var modifiers = Command | RawInputModifiers.Alt;
        Press(window, Key.Down, modifiers);
        Press(window, Key.Down, modifiers);
        Press(window, Key.Up, modifiers);
        Assert.Equal(98, Volume.Percent);
        Press(window, Key.V, modifiers);
        Assert.True(Volume.IsMuted);
        Press(window, Key.V, modifiers);
        Assert.False(Volume.IsMuted);

        Click(window, Part<Button>(window, "VolumeButton"));
        Press(window, Key.Down, modifiers);
        Assert.Equal(96, Volume.Percent);
        Press(window, Key.Down); // the slider's own key
        Assert.Equal(94, Volume.Percent);
        window.Close();
    }

    [AvaloniaFact]
    public void A_mouse_side_button_pressed_over_the_pop_up_runs_its_command_once()
    {
        var window = ShowWindow();
        var ran = new List<string>();
        window.Commands.Ran += (_, name) => ran.Add(name);
        Click(window, Part<Button>(window, "VolumeButton"));

        ClickInPopup(Popup(window).Slider, MouseButton.XButton2);

        Assert.Equal(["PlaybackNextTrack"], ran);
        window.Close();
    }

    [AvaloniaFact]
    public void While_muted_a_press_on_the_slider_and_page_up_set_a_level_and_a_drag_goes_on_from_there()
    {
        var window = ShowWindow();
        Volume.Set(0.8);
        Click(window, Part<Button>(window, "VolumeButton"));
        var slider = Popup(window).Slider;
        var popup = TopLevel.GetTopLevel(slider)!;
        Point At(double part) => slider.TranslatePoint(new Point(slider.Bounds.Width * part, slider.Bounds.Height / 2), popup)!.Value;
        Volume.ToggleMuteCommand.Execute(null);

        popup.MouseDown(At(0.5), MouseButton.Left);
        Assert.Equal((false, 50), (Volume.IsMuted, Volume.Percent));
        popup.MouseMove(At(1), RawInputModifiers.LeftMouseButton);
        Assert.Equal(100, Volume.Percent);
        popup.MouseUp(At(1), MouseButton.Left);

        Volume.ToggleMuteCommand.Execute(null);
        Press(window, Key.PageUp);
        Assert.Equal((false, 10), (Volume.IsMuted, Volume.Percent));
        window.Close();
    }

    public enum Way
    {
        Command,
        Wheel,
        SliderKey,
    }

    [AvaloniaTheory]
    [InlineData(Way.Command)]
    [InlineData(Way.Wheel)]
    [InlineData(Way.SliderKey)]
    public void While_muted_up_unmutes_at_2_per_cent_and_down_does_nothing(Way way)
    {
        var window = ShowWindow();
        Volume.Set(0.6);
        if (way == Way.SliderKey) Click(window, Part<Button>(window, "VolumeButton"));
        Volume.ToggleMuteCommand.Execute(null);
        void Move(bool up)
        {
            switch (way)
            {
                case Way.Command: _ = window.Commands.RunAsync(up ? "PlaybackVolumeUp" : "PlaybackVolumeDown"); break;
                case Way.Wheel: Wheel(window, Part<Button>(window, "VolumeButton"), up ? 1 : -1); break;
                case Way.SliderKey: Press(window, up ? Key.Up : Key.Down); break;
            }
        }

        Move(up: false);
        Assert.True(Volume.IsMuted);
        Volume.ToggleMuteCommand.Execute(null);
        Assert.Equal(60, Volume.Percent); // the level is back
        Volume.ToggleMuteCommand.Execute(null);

        Move(up: true);
        Assert.False(Volume.IsMuted);
        Assert.Equal(2, Volume.Percent);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void While_muted_setting_a_level_unmutes_at_it(bool withSlider)
    {
        var window = ShowWindow();
        Click(window, Part<Button>(window, "VolumeButton"));
        Volume.ToggleMuteCommand.Execute(null);

        if (withSlider) Popup(window).Slider.Value = 30;
        else window.Commands.Run("PlaybackVolumeGoto", 0.3);

        Assert.False(Volume.IsMuted);
        Assert.Equal((30, 30.0), (Volume.Percent, Popup(window).Slider.Value));
        window.Close();
    }

    [AvaloniaFact]
    public async Task What_plays_follows_the_volume_mute_and_the_scale_at_once()
    {
        await PlayToneAsync();
        var full = PlayedLevel();

        Volume.Set(0.5);
        Assert.Equal(-6.02, Decibels(PlayedLevel(), full), 0.1);
        _settings.Set(VolumeSettings.Logarithmic, true);
        Assert.Equal(-20, Decibels(PlayedLevel(), full), 0.1);
        Volume.Set(0.75);
        Assert.Equal(-10, Decibels(PlayedLevel(), full), 0.1);
        Volume.Set(0);
        Assert.Equal(0, PlayedLevel());
        Volume.Set(1);
        Assert.Equal(full, PlayedLevel(), 1e-4);
        _settings.Set(VolumeSettings.Logarithmic, false);

        Volume.ToggleMuteCommand.Execute(null);
        Assert.Equal(0, PlayedLevel());
        Volume.ToggleMuteCommand.Execute(null);
        Assert.Equal(full, PlayedLevel(), 1e-4);
    }

    [AvaloniaFact]
    public async Task Turning_it_up_while_muted_never_lets_the_level_from_before_through()
    {
        await PlayToneAsync();
        Volume.ToggleMuteCommand.Execute(null);
        Assert.Equal(0, PlayedLevel());
        var loudest = 0f;
        _settings.Changed += (_, _) => // between the new level and the end of mute
        {
            var samples = new float[4800 * 2];
            _capture.Drain(samples);
            loudest = samples.Max();
        };

        Volume.Up();

        Assert.Equal(0f, loudest);
        Assert.InRange(PlayedLevel(), 1e-4, 0.02);
    }

    [AvaloniaFact]
    public void The_volume_is_full_at_first_and_survives_a_restart_and_mute_does_not()
    {
        Assert.Equal(100, Volume.Percent);
        Volume.Set(0.36);
        _settings.Set(VolumeSettings.Logarithmic, true);
        Volume.ToggleMuteCommand.Execute(null);

        ReopenSettings();

        Assert.False(Volume.IsMuted);
        Assert.Equal(36, Volume.Percent);
        Assert.True(_settings.Get(VolumeSettings.Logarithmic));
    }

    [AvaloniaFact]
    public void A_level_out_of_range_in_the_settings_file_is_brought_into_it()
    {
        _settings.Set(VolumeSettings.Level, 7.0);
        Assert.Equal(100, Volume.Percent);
        _settings.Set(VolumeSettings.Level, -1.0);
        Assert.Equal(0, Volume.Percent);
    }

    [AvaloniaFact]
    public async Task The_logarithmic_scale_is_off_until_ticked_on_the_player_tab_and_applies_at_once()
    {
        await PlayToneAsync();
        var full = PlayedLevel();
        Volume.Set(0.5);
        var window = ShowWindow(sections: w => AllSections(w, English));
        var preferences = OpenPreferences(window);
        Part<TabControl>(preferences, "Tabs").SelectedIndex = 3;
        Dispatcher.UIThread.RunJobs();
        var check = Part<CheckBox>(preferences, "LogarithmicVolume");
        Assert.False(check.IsChecked);

        check.IsChecked = true;
        Click(Part<Button>(preferences, "SaveButton"));

        Assert.Equal(-20, Decibels(PlayedLevel(), full), 0.1);
        window.Close();
    }
}
