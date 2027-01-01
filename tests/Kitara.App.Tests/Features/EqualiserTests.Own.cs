using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.App.Commands;
using Kitara.App.Features.Equaliser;
using Kitara.App.Features.Messages;
using Kitara.Audio;
using Kitara.Audio.Tests;
using Kitara.Platform;
using Kitara.Playback;

namespace Kitara.App.Tests.Features;

// The user's own curves and presets: moving the sliders, saving and deleting.
public sealed partial class EqualiserTests
{
    private static Slider PreAmp(EqualiserWindow equaliser) => Part<Slider>(equaliser, "PreAmp");

    private static string? Shown(EqualiserWindow equaliser) => (Picker(equaliser).SelectedItem as EqualiserViewModel.Choice)?.Label;

    private static IEnumerable<double> Gains(EqualiserWindow equaliser) => Bands(equaliser).Select(s => s.Value);

    /// <summary>The place in the window that means <paramref name="gain"/> for the slider.</summary>
    private static Point PlaceOf(EqualiserWindow equaliser, Slider slider, double gain)
    {
        var track = slider.GetVisualDescendants().OfType<Track>().Single();
        var thumb = track.Thumb!.Bounds.Height;
        var y = (thumb / 2) + ((track.Bounds.Height - thumb) * (15 - gain) / 30);
        return track.TranslatePoint(new Point(track.Bounds.Width / 2, y), equaliser)!.Value;
    }

    /// <summary>Holds the slider's thumb and takes it to <paramref name="gain"/>, without letting go.</summary>
    private static void DragTo(EqualiserWindow equaliser, Slider slider, double gain)
    {
        equaliser.MouseDown(PlaceOf(equaliser, slider, slider.Value), MouseButton.Left);
        equaliser.MouseMove(PlaceOf(equaliser, slider, gain), RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();
    }

    private static void LetGo(EqualiserWindow equaliser, Slider slider)
    {
        equaliser.MouseUp(PlaceOf(equaliser, slider, slider.Value), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    // ------------------------------------------------------------------ the sliders

    [AvaloniaFact]
    public async Task Moving_a_slider_is_heard_at_once_and_makes_a_manual_curve_that_is_saved()
    {
        var path = TestMedia.WriteWav(_folder, "level.wav", 48000, 10 * 48000, _ => ((short)(Plain * short.MaxValue), (short)(Plain * short.MaxValue)));
        _settings.Set(EqualiserSettings.IsOn, true);
        _settings.Set(EqualiserSettings.Preset, "Rock");
        var window = ShowWindow();
        await _viewModel.OpenCommand.ExecuteAsync(path);
        UiWaitUntil(() => _viewModel.PlayerBar.IsPlaying, "playing");
        AssertHeard(Plain);
        var equaliser = await ShowEqualiserAsync(window);

        DragTo(equaliser, Bands(equaliser)[2], 9);
        LetGo(equaliser, Bands(equaliser)[2]);
        DragTo(equaliser, PreAmp(equaliser), -6);

        AssertHeard(Plain * Math.Pow(10, PreAmp(equaliser).Value / 20)); // still held
        Assert.InRange(PreAmp(equaliser).Value, -6.3, -5.7);
        Assert.Equal("Manual", Shown(equaliser));
        var gains = Gains(equaliser).ToList();
        Assert.InRange(gains[2], 8.7, 9.3);
        Assert.Equal([5.9, 4.8, gains[2], -1.8, -4.6, -1.1, 2.6, 5.5, 6.6, 7], gains); // the others as they were
        var preAmp = PreAmp(equaliser).Value;

        // Kitara closes while the slider is held.
        window.Close();
        ReopenSettings();
        equaliser = await ShowEqualiserAsync(ShowWindow());
        Assert.Equal((preAmp, "Manual"), (PreAmp(equaliser).Value, Shown(equaliser)));
        Assert.Equal(gains, Gains(equaliser));
    }

    [AvaloniaTheory]
    [InlineData(false, 0.1, 0)]
    [InlineData(false, -0.08, 0)]
    [InlineData(false, 0.12, 0.1)]
    [InlineData(false, -3.14159, -3.1)]
    [InlineData(false, 5.04, 5)] // back where it was
    [InlineData(true, 0.7, 0)]
    [InlineData(true, -0.66, 0)]
    [InlineData(true, 0.76, 0.8)]
    [InlineData(true, -15, -15)]
    public async Task Near_0_dB_a_slider_goes_to_0_and_else_to_a_tenth(bool isPreAmp, double moved, double gain)
    {
        _settings.Set(EqualiserSettings.Manual, new ManualCurve(5, [5, 0, 0, 0, 0, 0, 0, 0, 0, 0]));
        var equaliser = await ShowEqualiserAsync(ShowWindow());
        var slider = isPreAmp ? PreAmp(equaliser) : Bands(equaliser)[0];
        Assert.Equal(5, slider.Value);

        slider.SetCurrentValue(RangeBase.ValueProperty, moved); // as a drag and a screen reader do

        var stored = _settings.Get(EqualiserSettings.Manual)!;
        Assert.Equal(gain, isPreAmp ? stored.PreAmp : stored.Gains[0]);
        Assert.Equal(gain, slider.Value);
    }

    [AvaloniaFact]
    public async Task The_keyboard_moves_a_slider_to_0_and_away_from_it()
    {
        var equaliser = await ShowEqualiserAsync(ShowWindow());
        void AssertMoves(Slider slider, double step)
        {
            slider.Focus();
            var values = new List<double>();
            foreach (var key in new[] { Key.Up, Key.Up, Key.Down, Key.Down, Key.Down, Key.Up, Key.PageUp, Key.End, Key.Home })
            {
                Press(equaliser, key);
                values.Add(slider.Value);
            }

            Assert.Equal([step, 2 * step, step, 0, -step, 0, 3, 15, -15], values);
        }

        AssertMoves(Bands(equaliser)[4], 0.5);
        AssertMoves(PreAmp(equaliser), 1);
        Assert.Equal(-15, _settings.Get(EqualiserSettings.Manual)!.PreAmp);
    }

    [AvaloniaFact]
    public async Task The_gain_is_the_tooltip_which_stays_open_while_a_slider_moves()
    {
        _settings.Set(EqualiserSettings.Preset, "Rock");
        var equaliser = await ShowEqualiserAsync(ShowWindow());
        Assert.Equal(["+5.9 dB", "+4.8 dB", "+1.5 dB", "\u22121.8 dB"], Bands(equaliser).Take(4).Select(s => ToolTip.GetTip(s)));
        Assert.Equal("0 dB", ToolTip.GetTip(PreAmp(equaliser)));
        var slider = Bands(equaliser)[0];

        DragTo(equaliser, slider, 12);

        Assert.True(ToolTip.GetIsOpen(slider));
        Assert.Equal(slider.Value.ToString("+0.0") + " dB", ToolTip.GetTip(slider));
        LetGo(equaliser, slider);
        Picker(equaliser).Focus();
        Dispatcher.UIThread.RunJobs();
        Assert.False(ToolTip.GetIsOpen(slider));
    }

    [AvaloniaFact]
    public async Task Another_number_of_bands_keeps_the_shape_as_a_manual_curve_and_a_preset_sets_its_own_number()
    {
        _settings.Set(EqualiserSettings.Preset, "Bass Booster");
        var equaliser = await ShowEqualiserAsync(ShowWindow());
        var (ten, fifteen) = (Part<RadioButton>(equaliser, "TenBands"), Part<RadioButton>(equaliser, "FifteenBands"));
        Assert.True(ten.IsChecked);

        Click(equaliser, fifteen);

        Assert.Equal((15, "Manual", -6.0), (Bands(equaliser).Count, Shown(equaliser), PreAmp(equaliser).Value));
        Assert.Equal([5, 4.3, 3.7, 3], Gains(equaliser).Take(4)); // 5, 4, 3 and 2.1 dB an octave apart
        Assert.Equal(-0.4, Gains(equaliser).Last());

        Choose(equaliser, "Rock");
        Assert.Equal((10, true, false), (Bands(equaliser).Count, ten.IsChecked, fifteen.IsChecked));
        Assert.Equal("Rock", _settings.Get(EqualiserSettings.Preset));
        Choose(equaliser, "Manual");
        Assert.Equal((15, true, "Manual"), (Bands(equaliser).Count, fifteen.IsChecked, Shown(equaliser)));
        Assert.Equal(5, Gains(equaliser).First());
    }

    [AvaloniaFact]
    public async Task Reset_makes_a_flat_manual_curve_with_as_many_bands()
    {
        _settings.Set(EqualiserSettings.Preset, "Bass Booster");
        var equaliser = await ShowEqualiserAsync(ShowWindow());
        Click(equaliser, Part<RadioButton>(equaliser, "FifteenBands"));

        Click(equaliser, Part<Button>(equaliser, "ResetButton"));

        Assert.Equal((15, "Manual", 0.0), (Bands(equaliser).Count, Shown(equaliser), PreAmp(equaliser).Value));
        Assert.All(Gains(equaliser), gain => Assert.Equal(0, gain));
    }

    [AvaloniaTheory]
    [InlineData("""{ "preAmp": 0, "gains": [1, 2] }""")]
    [InlineData("""{ "preAmp": 99, "gains": [0, 0, 0, 0, 0, 0, 0, 0, 0, 0] }""")]
    [InlineData("""{ "gains": null }""")]
    [InlineData("\"loud\"")]
    public void A_manual_curve_spoilt_in_the_settings_file_is_flat(string json)
    {
        _settings.Dispose();
        Directory.CreateDirectory(SettingsFolder);
        File.WriteAllText(Path.Combine(SettingsFolder, "preferences.json"), $$"""{ "player.equaliser.manual": {{json}} }""");
        ReopenSettings();

        Assert.Equal(EqualiserCurve.Flat, EqualiserSettings.ChosenIn(_settings, _presets).CurveFor(null));
    }

    [AvaloniaTheory]
    [InlineData(14)]
    [InlineData(2)]
    [InlineData(-1)] // the pre-amplifier
    public async Task A_slider_changes_the_curve_that_is_shown_also_when_its_preset_has_just_gone(int band)
    {
        var shown = new EqualiserCurve(2, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15);
        _presets.Save("Mine", shown);
        _settings.Set(EqualiserSettings.Preset, "Mine");
        var equaliser = await ShowEqualiserAsync(ShowWindow());
        Assert.Equal(15, Bands(equaliser).Count);
        File.Delete(Path.Combine(EqualiserFolder, "Mine.sde"));
        _presets.Reload(); // the window hears of it with the next queued work

        (band < 0 ? PreAmp(equaliser) : Bands(equaliser)[band]).SetCurrentValue(RangeBase.ValueProperty, -5);
        Dispatcher.UIThread.RunJobs();

        var gains = shown.Gains.ToArray();
        if (band >= 0) gains[band] = -5;
        Assert.Equal(new EqualiserCurve(band < 0 ? -5 : 2, gains), EqualiserSettings.ChosenIn(_settings, _presets).CurveFor(null));
        Assert.Equal(("Manual", 15), (Shown(equaliser), Bands(equaliser).Count));
    }

    // ------------------------------------------------------------------ the list

    [AvaloniaTheory]
    [InlineData(HostOs.Windows, Key.Space)]
    [InlineData(HostOs.MacOS, Key.Enter)]
    public async Task The_open_list_keeps_its_choice_when_a_key_takes_the_selection_away(HostOs os, Key key)
    {
        _settings.Set(EqualiserSettings.Preset, "Rock");
        var equaliser = await ShowEqualiserAsync(ShowWindow(os));
        var picker = Picker(equaliser);
        picker.Focus();
        picker.IsDropDownOpen = true;
        Dispatcher.UIThread.RunJobs();

        Press(equaliser, key, RawInputModifiers.Control);

        Assert.Equal(("Rock", "Rock"), (Shown(equaliser), _settings.Get(EqualiserSettings.Preset)));
    }

    [AvaloniaFact]
    public async Task A_preset_file_copied_in_is_in_the_list_when_the_user_comes_back_to_the_window()
    {
        _settings.Set(EqualiserSettings.IsOn, true);
        _settings.Set(EqualiserSettings.Preset, "Copied"); // from a time when it was there
        var window = ShowWindow();
        var equaliser = await ShowEqualiserAsync(window);
        Assert.Null(Shown(equaliser));
        Assert.Equal("“Copied” not found", Picker(equaliser).PlaceholderText);
        Assert.All(Gains(equaliser), gain => Assert.Equal(0, gain));

        window.Activate();
        Directory.CreateDirectory(EqualiserFolder);
        File.WriteAllText(Path.Combine(EqualiserFolder, "Copied.sde"), "[Equalizer]\nLeft1=4\nLeft15=-3\n");
        equaliser.Activate();

        UiWaitUntil(() => Shown(equaliser) == "Copied", "the preset is there");
        Assert.Equal((15, 4.0, -3.0), (Bands(equaliser).Count, Gains(equaliser).First(), Gains(equaliser).Last()));

        // And away again.
        File.Delete(Path.Combine(EqualiserFolder, "Copied.sde"));
        window.Activate();
        equaliser.Activate();
        UiWaitUntil(() => Shown(equaliser) is null, "the preset is gone");
        Assert.All(Gains(equaliser), gain => Assert.Equal(0, gain));
        Assert.Equal(EqualiserCurve.Flat, EqualiserSettings.HeardIn(_settings, _presets)!.CurveFor(null));
    }

    // ------------------------------------------------------------------ saving

    private static SavePresetWindow OpenSave(EqualiserWindow equaliser)
    {
        Click(equaliser, Part<Button>(equaliser, "SavePresetButton"));
        return equaliser.OwnedWindows.OfType<SavePresetWindow>().Single();
    }

    /// <summary>Types the name in place of what is in the box, and presses Enter.</summary>
    private static void SaveAs(SavePresetWindow dialog, string name)
    {
        var box = Part<TextBox>(dialog, "NameBox");
        Assert.True(box.IsFocused);
        box.SelectAll();
        Press(dialog, Key.Delete);
        dialog.KeyTextInput(name);
        Press(dialog, Key.Enter);
    }

    private static void Answer(Window asking, string question, string button)
    {
        UiWaitUntil(() => asking.OwnedWindows.OfType<MessageDialog>().Any(), "it asks");
        var dialog = asking.OwnedWindows.OfType<MessageDialog>().Single();
        Assert.Equal(question, dialog.Text);
        Click(Part<Button>(dialog, button));
    }

    [AvaloniaFact]
    public async Task Save_preset_asks_for_a_name_and_chooses_the_result_also_after_a_restart()
    {
        _settings.Set(EqualiserSettings.Preset, "Rock");
        var window = ShowWindow();
        var equaliser = await ShowEqualiserAsync(window);
        Click(equaliser, Part<RadioButton>(equaliser, "FifteenBands"));
        var gains = Gains(equaliser).ToList();

        var dialog = OpenSave(equaliser);
        Assert.Equal("", Part<TextBox>(dialog, "NameBox").Text);
        SaveAs(dialog, "My Rock");

        UiWaitUntil(() => Shown(equaliser) == "My Rock", "it is chosen");
        Assert.False(dialog.IsVisible);
        Assert.True(File.Exists(Path.Combine(EqualiserFolder, "My Rock.sde")));
        window.Close();
        ReopenSettings();
        equaliser = await ShowEqualiserAsync(ShowWindow());
        Assert.Equal("My Rock", Shown(equaliser));
        Assert.Equal(gains, Gains(equaliser));
    }

    [AvaloniaFact]
    public async Task Save_preset_replaces_one_of_the_users_only_after_a_yes()
    {
        _presets.Save("Mine", new EqualiserCurve(0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1));
        var equaliser = await ShowEqualiserAsync(ShowWindow());
        UiWaitUntil(() => Picker(equaliser).ItemCount == 32, "it is listed");
        Choose(equaliser, "Mine");
        Click(equaliser, Part<Button>(equaliser, "ResetButton"));

        var dialog = OpenSave(equaliser);
        SaveAs(dialog, "mine");
        Answer(dialog, "You already have a preset “Mine”. Replace it?", "NoButton");
        Assert.True(dialog.IsVisible);
        _presets.Reload();
        Assert.Equal(1, _presets.All.Find("Mine")!.Curve.Gains[0]);

        SaveAs(dialog, "mine");
        Answer(dialog, "You already have a preset “Mine”. Replace it?", "YesButton");
        UiWaitUntil(() => !dialog.IsVisible, "it is saved");
        Assert.Equal((EqualiserCurve.Flat, "Mine"), (_presets.All.Find("Mine")!.Curve, Shown(equaliser)));
        Assert.Single(Directory.GetFiles(EqualiserFolder));

        Assert.Equal("Mine", Part<TextBox>(OpenSave(equaliser), "NameBox").Text); // the next time, its name is there to keep
    }

    [AvaloniaTheory]
    [InlineData("", "Type a name for the preset.")]
    [InlineData("AC/DC", "A name can't contain any of these characters: < > : \" / \\ | ? *")]
    [InlineData("Loud.", "A name can't begin or end with a dot.")]
    [InlineData("nul", "This name is reserved. Choose another one.")]
    [InlineData("manual", "This name is reserved. Choose another one.")]
    [InlineData("auto-select by genre", "This name is reserved. Choose another one.")]
    public async Task A_name_that_cannot_be_used_is_refused_with_an_explanation(string name, string explanation)
    {
        var equaliser = await ShowEqualiserAsync(ShowWindow());
        var dialog = OpenSave(equaliser);

        SaveAs(dialog, name);

        var problem = Part<TextBlock>(dialog, "Problem");
        Assert.Equal((explanation, true), (problem.Text, problem.IsEffectivelyVisible));
        Assert.False(Directory.Exists(EqualiserFolder));
        SaveAs(dialog, "Loud");
        UiWaitUntil(() => Shown(equaliser) == "Loud", "another name works");
    }

    [AvaloniaFact]
    public async Task A_preset_that_cannot_be_written_says_so_and_changes_nothing()
    {
        File.WriteAllText(EqualiserFolder, "a file with the folder's name");
        _settings.Set(EqualiserSettings.Preset, "Rock");
        var equaliser = await ShowEqualiserAsync(ShowWindow());
        var dialog = OpenSave(equaliser);

        SaveAs(dialog, "Mine");

        var problem = Part<TextBlock>(dialog, "Problem");
        UiWaitUntil(() => problem.IsVisible, "it says so");
        Assert.StartsWith("The preset could not be saved: ", problem.Text);
        Assert.Equal((true, "Rock"), (Part<Button>(dialog, "SaveButton").IsEnabled, Shown(equaliser)));
        Press(dialog, Key.Escape);
        Assert.False(dialog.IsVisible);
    }

    [AvaloniaFact]
    public async Task AltGr_types_in_the_name_box()
    {
        var window = ShowWindow(HostOs.Windows);
        var dialog = OpenSave(await ShowEqualiserAsync(window));
        var ran = new List<string>();
        window.Commands.Ran += (_, name) => ran.Add(name);
        var down = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.V, KeyModifiers = KeyModifiers.Control | KeyModifiers.Alt, KeySymbol = "“" }; // as on a German keyboard

        Part<TextBox>(dialog, "NameBox").RaiseEvent(down);

        Assert.False(down.Handled); // else Windows doesn't send the character
        Assert.Empty(ran);
        Press(dialog, Key.S, RawInputModifiers.Control);
        Assert.Equal(["PlaybackStop"], ran); // other Hotkeys still work
    }

    [AvaloniaFact]
    public async Task A_window_closed_while_it_saves_does_not_choose_the_preset()
    {
        _settings.Set(EqualiserSettings.Preset, "Rock");
        var equaliser = await ShowEqualiserAsync(ShowWindow());
        var dialog = OpenSave(equaliser);
        Part<TextBox>(dialog, "NameBox").Text = "Mine";

        Directory.CreateDirectory(EqualiserFolder);
        using (HoldPresets()) // the file is not written before the window is closed
        {
            Part<Button>(dialog, "SaveButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            dialog.Close();
        }

        UiWaitUntil(() => Picker(equaliser).ItemCount == 32, "the file is written, as it was too late to stop that");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(("Rock", "Rock"), (Shown(equaliser), _settings.Get(EqualiserSettings.Preset)));
        Assert.Empty(equaliser.OwnedWindows);
    }

    // ------------------------------------------------------------------ deleting

    /// <summary>Keeps the user's preset files readable but not to be deleted, as the system does it, until it is disposed.</summary>
    private sealed class Undeletable : IDisposable
    {
        private readonly string _folder;
        private readonly List<FileStream> _open = [];

        public Undeletable(string folder)
        {
            _folder = folder;
            if (OperatingSystem.IsWindows()) _open.AddRange(Directory.GetFiles(folder).Select(f => new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.Read)));
            else File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        public void Dispose()
        {
            foreach (var file in _open) file.Dispose();
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(_folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)] // the message is over the main window then
    public async Task A_preset_that_cannot_be_deleted_says_so_and_stays(bool closesMeanwhile)
    {
        _presets.Save("Mine", new EqualiserCurve(-6, new double[10]));
        _settings.Set(EqualiserSettings.Preset, "Mine");
        var window = ShowWindow();
        var equaliser = await ShowEqualiserAsync(window);
        using var undeletable = new Undeletable(EqualiserFolder);
        Click(equaliser, Part<Button>(equaliser, "DeletePresetButton"));
        var question = equaliser.OwnedWindows.OfType<MessageDialog>().Single();

        using (HoldPresets()) // the file is not tried before the window is closed: with the message shown, closing it would close that too
        {
            Part<Button>(question, "YesButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (closesMeanwhile) equaliser.Close();
        }

        var asking = closesMeanwhile ? (Window)window : equaliser;
        UiWaitUntil(() => asking.OwnedWindows.OfType<MessageDialog>().Any(d => d != question), "it says so");
        var message = asking.OwnedWindows.OfType<MessageDialog>().Single();
        Assert.StartsWith("The preset “Mine” could not be deleted: ", message.Text);
        Click(Part<Button>(message, "OkButton"));
        Assert.True(_presets.IsOwn("Mine"));
        Assert.Equal("Mine", _settings.Get(EqualiserSettings.Preset));
    }

    [AvaloniaFact]
    public async Task Delete_removes_only_an_own_preset_and_asks_first()
    {
        _presets.Save("Mine", new EqualiserCurve(-6, new double[10]));
        _presets.Save("Rock", new EqualiserCurve(-6, new double[15]));
        var equaliser = await ShowEqualiserAsync(ShowWindow());
        UiWaitUntil(() => Picker(equaliser).ItemCount == 32, "they are listed");
        var delete = Part<Button>(equaliser, "DeletePresetButton");
        Assert.False(delete.IsEnabled); // Manual
        Choose(equaliser, "Jazz");
        Assert.False(delete.IsEnabled);

        Choose(equaliser, "Rock");
        Click(equaliser, delete);
        Answer(equaliser, "Delete the preset “Rock”?", "NoButton");
        Assert.Equal((-6, 2), (PreAmp(equaliser).Value, Directory.GetFiles(EqualiserFolder).Length));

        // The built-in one comes back in its place.
        Click(equaliser, delete);
        Answer(equaliser, "Delete the preset “Rock”?", "YesButton");
        UiWaitUntil(() => !delete.IsEnabled, "it is deleted");
        Assert.Equal((10, 5.9, "Rock"), (Bands(equaliser).Count, Gains(equaliser).First(), Shown(equaliser)));
        Assert.Equal(["Mine.sde"], Directory.GetFiles(EqualiserFolder).Select(Path.GetFileName));

        // Without one, it is flat.
        Choose(equaliser, "Mine");
        Click(equaliser, delete);
        Answer(equaliser, "Delete the preset “Mine”?", "YesButton");
        UiWaitUntil(() => !delete.IsEnabled, "it is deleted");
        Assert.Equal((null, "“Mine” not found", 0.0), (Shown(equaliser), Picker(equaliser).PlaceholderText, PreAmp(equaliser).Value));
        Assert.Equal(EqualiserCurve.Flat, EqualiserSettings.ChosenIn(_settings, _presets).CurveFor(null));
        Assert.DoesNotContain(Picker(equaliser).Items.OfType<EqualiserViewModel.Choice>(), c => c.Label == "Mine");
    }
}
