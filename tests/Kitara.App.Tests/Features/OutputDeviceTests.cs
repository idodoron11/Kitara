using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.App.Features.NowPlaying;
using Kitara.Audio;
using Kitara.Audio.Tests;
using Kitara.Playback;

namespace Kitara.App.Tests.Features;

/// <summary>Choosing the output device in Preferences, with a capture output that acts as several devices, and what the message bar says when it is missing.</summary>
public sealed class OutputDeviceTests : MainWindowTestBase
{
    private static readonly CaptureDevice Speakers = new(new AudioDevice("1", "Speakers"), 48000);
    private static readonly CaptureDevice Headphones = new(new AudioDevice("2", "Headphones"), 44100);

    private volatile IReadOnlyList<AudioDevice> _devices = [Speakers.Device, Headphones.Device];
    private int _reads;

    public OutputDeviceTests() => _capture.Devices = [Speakers, Headphones];

    private Task PlayToneAsync(string name = "tone.wav") => _viewModel.OpenCommand.ExecuteAsync(TestMedia.WriteToneWav(_folder, name, 48000, 30 * 48000));

    private (Window Preferences, ComboBox Picker) OpenPlayerTab(Func<IReadOnlyList<AudioDevice>>? listDevices = null, bool? offersExclusive = null, IReadOnlyList<ExclusiveDevice>? forExclusive = null)
    {
        var window = ShowWindow(sections: w => AllSections(w, English, listDevices ?? (() =>
        {
            Assert.False(Dispatcher.UIThread.CheckAccess(), "The list is read on the UI thread");
            var devices = _devices;
            Interlocked.Increment(ref _reads);
            return devices;
        }), offersExclusive, forExclusive));
        var preferences = OpenPreferences(window);
        Part<TabControl>(preferences, "Tabs").SelectedIndex = 3;
        Dispatcher.UIThread.RunJobs();
        return (preferences, Part<ComboBox>(preferences, "OutputDevice"));
    }

    private static string[] LinesOf(ComboBox picker) => [.. picker.Items.Select(line => line!.ToString()!)];

    private static void WaitForLines(ComboBox picker, params string[] lines) => UiWaitUntil(() => LinesOf(picker).SequenceEqual(lines), $"the list shows {string.Join(", ", lines)}");

    [AvaloniaFact]
    public async Task The_device_picked_on_the_player_tab_plays_on_from_there_and_is_saved()
    {
        await PlayToneAsync();
        _nowPlaying.Pause();
        UiWaitUntil(() =>
        {
            while (_capture.Drain(new float[960]) > 0) { }
            return _capture.IsFadedOut && _nowPlaying.Current.State == PlayerState.Paused;
        }, "it is paused");
        _nowPlaying.Seek(TimeSpan.FromSeconds(12));
        UiWaitUntil(() => _nowPlaying.Current.Position == TimeSpan.FromSeconds(12), "it is at the position");
        var (preferences, picker) = OpenPlayerTab();
        WaitForLines(picker, "Default device", "Speakers", "Headphones");
        Assert.Equal(0, picker.SelectedIndex);

        picker.SelectedIndex = 2;
        await _player.HoldNextAsync();
        Assert.Equal(Speakers, _capture.OpenDevice); // not before it is applied
        Click(Part<Button>(preferences, "ApplyButton"));

        UiWaitUntil(() => _capture.OpenDevice == Headphones, "the other device is open");
        await _player.HoldNextAsync();
        Assert.Equal((PlayerState.Paused, TimeSpan.FromSeconds(12)), (_nowPlaying.Current.State, _nowPlaying.Current.Position));
        _nowPlaying.Play();
        UiWaitUntil(() => _capture.Drain(new float[960]) > 0, "it plays");
        foreach (var window in new[] { preferences, (Window)preferences.Owner! }) window.Close();
        ReopenSettings();
        Assert.Equal(Headphones.Device, _settings.Get(NowPlayingSettings.OutputDevice));
    }

    [AvaloniaFact]
    public void The_list_is_read_when_preferences_opens_and_whenever_the_box_does()
    {
        var (_, picker) = OpenPlayerTab();
        WaitForLines(picker, "Default device", "Speakers", "Headphones");
        picker.SelectedIndex = 2;
        Assert.Equal(1, _reads);
        _devices = [new AudioDevice("3", "Monitor"), Headphones.Device];

        picker.IsDropDownOpen = true;

        WaitForLines(picker, "Default device", "Monitor", "Headphones");
        Assert.Equal((2, 2), (picker.SelectedIndex, _reads));
        picker.IsDropDownOpen = false;
        _devices = [];
        picker.IsDropDownOpen = true;
        WaitForLines(picker, "Default device", "Headphones"); // what is picked stays
        Assert.Equal(1, picker.SelectedIndex);
    }

    [AvaloniaFact]
    public async Task A_list_that_comes_after_a_later_one_is_not_shown()
    {
        var reads = new[] { new TaskCompletionSource<IReadOnlyList<AudioDevice>>(), new TaskCompletionSource<IReadOnlyList<AudioDevice>>() };
        var (_, picker) = OpenPlayerTab(() => reads[Interlocked.Increment(ref _reads) - 1].Task.GetAwaiter().GetResult());
        UiWaitUntil(() => Volatile.Read(ref _reads) == 1, "the first read is under way");
        picker.IsDropDownOpen = true;
        UiWaitUntil(() => Volatile.Read(ref _reads) == 2, "the second is too");
        reads[1].SetResult([Speakers.Device, Headphones.Device]);
        WaitForLines(picker, "Default device", "Speakers", "Headphones");

        reads[0].SetResult([Speakers.Device]);
        for (var i = 0; i < 20; i++) // it has nothing to tell that it was dropped
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
        }

        Assert.Equal(["Default device", "Speakers", "Headphones"], LinesOf(picker));
    }

    [AvaloniaFact]
    public void A_saved_device_is_shown_before_the_list_is_read_and_under_its_present_name_after()
    {
        _settings.Set(NowPlayingSettings.OutputDevice, new AudioDevice("2", "Old headphones"));
        using var isRead = new ManualResetEventSlim();
        var (preferences, picker) = OpenPlayerTab(() =>
        {
            isRead.Wait(TimeSpan.FromSeconds(20));
            return _devices;
        });
        Assert.Equal(["Default device", "Old headphones"], LinesOf(picker));
        Assert.Equal(1, picker.SelectedIndex);
        isRead.Set();

        WaitForLines(picker, "Default device", "Speakers", "Headphones");
        Assert.Equal(2, picker.SelectedIndex);
        Click(Part<Button>(preferences, "ApplyButton"));
        Assert.Equal("Old headphones", _settings.Get(NowPlayingSettings.OutputDevice)?.Name); // to look at it changes nothing
    }

    [AvaloniaFact]
    public void Of_two_devices_with_the_same_name_the_one_that_is_picked_is_saved()
    {
        _devices = [new AudioDevice("1", "USB Audio"), new AudioDevice("2", "USB Audio")];
        var (preferences, picker) = OpenPlayerTab();
        WaitForLines(picker, "Default device", "USB Audio", "USB Audio");

        picker.SelectedIndex = 2;
        Click(Part<Button>(preferences, "ApplyButton"));

        Assert.Equal(new AudioDevice("2", "USB Audio"), _settings.Get(NowPlayingSettings.OutputDevice));
    }

    [AvaloniaTheory]
    [InlineData("{}")]
    [InlineData("{\"Id\":\"2\"}")]
    public async Task A_setting_spoiled_by_hand_is_the_default_device(string json)
    {
        _settings.Set(NowPlayingSettings.OutputDevice, Headphones.Device);
        await SpoilSettingAsync("player.output.device", json);

        await PlayToneAsync();
        var (_, picker) = OpenPlayerTab();

        Assert.Equal(Speakers, _capture.OpenDevice);
        WaitForLines(picker, "Default device", "Speakers", "Headphones");
        Assert.Equal(0, picker.SelectedIndex);
    }

    // ------------------------------------------------------------------ exclusive mode

    private const int Shared = 0, Exclusive = 1; // the lines of the mode

    private static ComboBox ModeOf(Window preferences) => Part<ComboBox>(preferences, "OutputMode");

    private static bool Warns(Window preferences) => Part<TextBlock>(preferences, "ExclusiveWarning").IsVisible;

    [AvaloniaFact]
    public async Task Exclusive_mode_lists_only_devices_starts_on_the_default_one_and_is_used_once_applied()
    {
        await PlayToneAsync();
        var (preferences, picker) = OpenPlayerTab(offersExclusive: true);
        WaitForLines(picker, "Default device", "Speakers", "Headphones");
        var mode = ModeOf(preferences);
        Assert.Equal(["Shared", "Exclusive"], LinesOf(mode));
        Assert.Equal((Shared, false), (mode.SelectedIndex, Warns(preferences)));

        mode.SelectedIndex = Exclusive;

        Assert.Equal(["Speakers", "Headphones"], LinesOf(picker));
        Assert.Equal((0, true), (picker.SelectedIndex, Warns(preferences)));
        await _player.HoldNextAsync();
        Assert.False(_capture.Format.IsExclusive); // not before it is applied
        Click(Part<Button>(preferences, "ApplyButton"));
        UiWaitUntil(() =>
        {
            _capture.Drain(new float[96]); // what plays is silenced before it moves
            return _capture.Format == new AudioFormat(48000, 2, IsExclusive: true);
        }, "it is open exclusively");
        Assert.Equal(Speakers, _capture.OpenDevice);
        Assert.Equal((OutputMode.Exclusive, Speakers.Device), (_settings.Get(NowPlayingSettings.OutputMode), _settings.Get(NowPlayingSettings.OutputDevice)));
    }

    [AvaloniaFact]
    public void Exclusive_mode_is_not_saved_before_there_is_a_device_for_it()
    {
        _devices = [];
        var (preferences, picker) = OpenPlayerTab(offersExclusive: true);
        UiWaitUntil(() => Volatile.Read(ref _reads) > 0, "the list is read");
        ModeOf(preferences).SelectedIndex = Exclusive;
        var note = Part<TextBlock>(preferences, "ExclusiveWarning");
        Assert.Equal((-1, true, "Choose a sound device: exclusive mode needs one."), (picker.SelectedIndex, note.IsVisible, note.Text));
        Part<TabControl>(preferences, "Tabs").SelectedIndex = 0;

        Click(Part<Button>(preferences, "SaveButton"));

        Assert.True(preferences.IsVisible); // and back on the tab with the note
        Assert.Equal(3, Part<TabControl>(preferences, "Tabs").SelectedIndex);
        Assert.Equal(OutputMode.Shared, _settings.Get(NowPlayingSettings.OutputMode));

        _devices = [Speakers.Device, Headphones.Device];
        picker.IsDropDownOpen = true; // which reads the list again
        WaitForLines(picker, "Speakers", "Headphones");
        Assert.Equal("Other programs can't use this device while Kitara is playing or paused.", note.Text);
        Click(Part<Button>(preferences, "SaveButton"));

        Assert.Equal((OutputMode.Exclusive, Speakers.Device), (_settings.Get(NowPlayingSettings.OutputMode), _settings.Get(NowPlayingSettings.OutputDevice)));
    }

    [AvaloniaFact]
    public void Back_in_shared_mode_the_default_device_is_chosen_again_unless_the_user_picked_one()
    {
        var (preferences, picker) = OpenPlayerTab(offersExclusive: true);
        WaitForLines(picker, "Default device", "Speakers", "Headphones");
        var mode = ModeOf(preferences);
        mode.SelectedIndex = Exclusive;
        mode.SelectedIndex = Shared;
        Assert.Equal(["Default device", "Speakers", "Headphones"], LinesOf(picker));
        Assert.Equal((0, false), (picker.SelectedIndex, Warns(preferences)));

        mode.SelectedIndex = Exclusive;
        picker.SelectedIndex = 1;
        mode.SelectedIndex = Shared;
        Assert.Equal(2, picker.SelectedIndex);

        Click(Part<Button>(preferences, "ApplyButton"));
        Assert.Equal(Headphones.Device, _settings.Get(NowPlayingSettings.OutputDevice));
    }

    // As on Linux: the cards have other identifiers and names than the outputs of the sound server.
    private static readonly AudioDevice HeadphonesCard = new("hw:CARD=DAC,DEV=0", "USB DAC, USB Audio"), Hdmi = new("hw:CARD=PCH,DEV=3", "HDA Intel PCH, HDMI 0");
    private static readonly ExclusiveDevice[] Cards = [new(Hdmi, []), new(HeadphonesCard, [Headphones.Device])];

    [AvaloniaFact]
    public void Where_exclusive_mode_has_other_devices_the_same_one_stays_chosen_and_comes_back()
    {
        _settings.Set(NowPlayingSettings.OutputDevice, Headphones.Device);
        var (preferences, picker) = OpenPlayerTab(offersExclusive: true, forExclusive: Cards);
        WaitForLines(picker, "Default device", "Speakers", "Headphones");
        var mode = ModeOf(preferences);

        mode.SelectedIndex = Exclusive;
        Assert.Equal(["HDA Intel PCH, HDMI 0", "USB DAC, USB Audio"], LinesOf(picker));
        Assert.Equal(1, picker.SelectedIndex);
        mode.SelectedIndex = Shared;
        Assert.Equal(["Default device", "Speakers", "Headphones"], LinesOf(picker));
        Assert.Equal(2, picker.SelectedIndex);

        // One that the other mode doesn't have comes back too, unless another one is picked meanwhile.
        picker.SelectedIndex = 1;
        mode.SelectedIndex = Exclusive;
        Assert.Equal(0, picker.SelectedIndex);
        mode.SelectedIndex = Shared;
        Assert.Equal(1, picker.SelectedIndex);
        mode.SelectedIndex = Exclusive;
        picker.SelectedIndex = 1;
        mode.SelectedIndex = Shared;
        Assert.Equal(2, picker.SelectedIndex);

        mode.SelectedIndex = Exclusive;
        Click(Part<Button>(preferences, "ApplyButton"));
        Assert.Equal((OutputMode.Exclusive, HeadphonesCard), (_settings.Get(NowPlayingSettings.OutputMode), _settings.Get(NowPlayingSettings.OutputDevice)));
    }

    [AvaloniaFact]
    public void The_mode_can_be_chosen_before_the_devices_are_known()
    {
        using var isRead = new ManualResetEventSlim();
        var (preferences, picker) = OpenPlayerTab(() =>
        {
            isRead.Wait(TimeSpan.FromSeconds(20));
            return _devices;
        }, offersExclusive: true, Cards);
        ModeOf(preferences).SelectedIndex = Exclusive;
        Assert.Empty(LinesOf(picker));
        isRead.Set();

        WaitForLines(picker, "HDA Intel PCH, HDMI 0", "USB DAC, USB Audio");
        Assert.Equal(0, picker.SelectedIndex);
        ModeOf(preferences).SelectedIndex = Shared;
        Assert.Equal(0, picker.SelectedIndex);
        Click(Part<Button>(preferences, "ApplyButton"));
        Assert.Null(_settings.Get(NowPlayingSettings.OutputDevice));
    }

    [AvaloniaFact]
    public async Task What_is_saved_of_exclusive_mode_holds_at_the_next_start()
    {
        _settings.Set(NowPlayingSettings.OutputDevice, Headphones.Device);
        _settings.Set(NowPlayingSettings.OutputMode, OutputMode.Exclusive);
        ReopenSettings();

        await PlayToneAsync();
        var (preferences, picker) = OpenPlayerTab(offersExclusive: true);

        Assert.Equal((Headphones, new AudioFormat(48000, 2, IsExclusive: true)), (_capture.OpenDevice, _capture.Format));
        WaitForLines(picker, "Speakers", "Headphones");
        Assert.Equal((Exclusive, 1, true), (ModeOf(preferences).SelectedIndex, picker.SelectedIndex, Warns(preferences)));
    }

    [AvaloniaFact]
    public async Task Where_exclusive_mode_is_not_offered_a_saved_one_plays_in_shared_mode_and_is_kept()
    {
        _capture.ActAsSystemWithoutExclusive();
        _settings.Set(NowPlayingSettings.OutputDevice, Headphones.Device);
        _settings.Set(NowPlayingSettings.OutputMode, OutputMode.Exclusive);

        await PlayToneAsync();
        var (preferences, picker) = OpenPlayerTab(offersExclusive: false);

        Assert.Equal((Headphones, new AudioFormat(44100, 2)), (_capture.OpenDevice, _capture.Format));
        WaitForLines(picker, "Default device", "Speakers", "Headphones");
        Assert.DoesNotContain(preferences.GetVisualDescendants().OfType<ComboBox>(), box => box.Name == "OutputMode");
        Assert.False(Warns(preferences));
        picker.SelectedIndex = 1;
        Click(Part<Button>(preferences, "ApplyButton"));
        Assert.Equal(OutputMode.Exclusive, _settings.Get(NowPlayingSettings.OutputMode));
    }

    [AvaloniaFact]
    public async Task A_device_that_another_program_has_exclusively_stops_playback_with_the_message()
    {
        _capture.Devices = [Speakers, Headphones with { IsTaken = true }];
        _settings.Set(NowPlayingSettings.OutputDevice, Headphones.Device);
        _settings.Set(NowPlayingSettings.OutputMode, OutputMode.Exclusive);

        await PlayToneAsync();

        WaitForMessage("No output device could be opened. Check your output device.");
        Assert.Equal(PlayerState.Stopped, _nowPlaying.Current.State);
    }

    [AvaloniaTheory]
    [InlineData(true, "Headphones is in use by another program. Playing in shared mode.")]
    [InlineData(false, "Headphones doesn't allow exclusive mode. Playing in shared mode.")]
    public async Task A_device_that_is_not_had_exclusively_plays_in_shared_mode_and_that_is_said_once_at_each_start(bool isInUse, string message)
    {
        _capture.Devices = [Speakers, Headphones with { IsInUse = isInUse, RefusesExclusive = !isInUse }];
        _settings.Set(NowPlayingSettings.OutputDevice, Headphones.Device);
        _settings.Set(NowPlayingSettings.OutputMode, OutputMode.Exclusive);

        await PlayToneAsync();
        WaitForMessage(message);
        Assert.Equal((Headphones.Device, new AudioFormat(44100, 2), PlayerState.Playing), (_capture.OpenDevice!.Device, _capture.Format, _nowPlaying.Current.State));
        var (preferences, picker) = OpenPlayerTab(offersExclusive: true);
        WaitForLines(picker, "Speakers", "Headphones");
        Assert.Equal((Exclusive, 1), (ModeOf(preferences).SelectedIndex, picker.SelectedIndex));
        Assert.Equal(OutputMode.Exclusive, _settings.Get(NowPlayingSettings.OutputMode));

        _viewModel.Message.DismissCommand.Execute(null);
        await PlayToneAsync("another.wav");
        UiWaitUntil(() => _nowPlaying.Current.Playing?.Entry.Path.EndsWith("another.wav", StringComparison.Ordinal) == true, "the other plays");
        Dispatcher.UIThread.RunJobs();
        Assert.False(_viewModel.Message.IsVisible);

        _nowPlaying.Stop();
        UiWaitUntil(() => _nowPlaying.Current.State == PlayerState.Stopped, "it has stopped");
        _nowPlaying.Play();
        WaitForMessage(message);

        _nowPlaying.Stop();
        UiWaitUntil(() => _nowPlaying.Current.State == PlayerState.Stopped, "it has stopped again");
        _capture.Devices = [Speakers, Headphones];
        _nowPlaying.Play();
        UiWaitUntil(() => !_viewModel.Message.IsVisible, "it plays as chosen");
        Assert.True(_capture.Format.IsExclusive);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task One_that_shared_mode_does_not_have_was_not_found_and_the_default_device_plays(bool isInUse)
    {
        _capture.Devices = [Speakers, Headphones with { IsInUse = isInUse, RefusesExclusive = !isInUse, IsNotShared = true }];
        _settings.Set(NowPlayingSettings.OutputDevice, Headphones.Device);
        _settings.Set(NowPlayingSettings.OutputMode, OutputMode.Exclusive);

        await PlayToneAsync();

        WaitForMessage("Headphones was not found. Playing on the default device.");
        Assert.Equal((Speakers, new AudioFormat(48000, 2)), (_capture.OpenDevice, _capture.Format));
        Assert.Equal((OutputMode.Exclusive, Headphones.Device), (_settings.Get(NowPlayingSettings.OutputMode), _settings.Get(NowPlayingSettings.OutputDevice)));
    }

    [AvaloniaFact]
    public async Task Shared_mode_instead_is_said_beside_a_failure_and_gives_way_to_a_missing_device()
    {
        const string InUse = "Headphones is in use by another program. Playing in shared mode.";
        _capture.Devices = [Speakers, Headphones with { IsInUse = true }];
        _settings.Set(NowPlayingSettings.OutputDevice, Headphones.Device);
        _settings.Set(NowPlayingSettings.OutputMode, OutputMode.Exclusive);
        await PlayToneAsync();
        WaitForMessage(InUse);

        await _viewModel.OpenCommand.ExecuteAsync(Path.Combine(_folder, "missing.flac"));
        UiWaitUntil(() => _viewModel.Message.Text.Contains("missing.flac", StringComparison.Ordinal), "the failure shows");
        Assert.EndsWith(" " + InUse, _viewModel.Message.Text, StringComparison.Ordinal);

        _viewModel.Message.DismissCommand.Execute(null);
        await PlayToneAsync();
        _capture.SimulateUnplugged(_capture.Devices[1]);
        WaitForMessage(Lost);
        _nowPlaying.Play();
        WaitForMessage("Headphones was not found. Playing on the default device.");
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Nothing_is_said_about_a_device_or_mode_any_more_once_another_is_chosen(bool isMissing, bool isStopped)
    {
        _capture.Devices = isMissing ? [Speakers] : [Speakers, Headphones with { IsInUse = true }];
        _settings.Set(NowPlayingSettings.OutputDevice, Headphones.Device);
        _settings.Set(NowPlayingSettings.OutputMode, OutputMode.Exclusive);
        await PlayToneAsync();
        WaitForMessage(isMissing ? "Headphones was not found. Playing on the default device." : "Headphones is in use by another program. Playing in shared mode.");
        if (isStopped) _nowPlaying.Stop();
        else _nowPlaying.Pause();
        UiWaitUntil(() =>
        {
            _capture.Drain(new float[960]);
            return _nowPlaying.Current.State == (isStopped ? PlayerState.Stopped : PlayerState.Paused) && (_capture.IsFadedOut || _capture.Format == default);
        }, "it is silent");
        Assert.True(_viewModel.Message.IsVisible);

        if (isMissing) _settings.Set(NowPlayingSettings.OutputDevice, Speakers.Device);
        else _settings.Set(NowPlayingSettings.OutputMode, OutputMode.Shared);

        UiWaitUntil(() => !_viewModel.Message.IsVisible, "it is gone");
    }

    [AvaloniaFact]
    public async Task When_shared_mode_instead_is_lost_too_only_the_failure_is_said()
    {
        _capture.Devices = [Speakers, Headphones with { IsInUse = true }];
        _settings.Set(NowPlayingSettings.OutputDevice, Headphones.Device);
        _settings.Set(NowPlayingSettings.OutputMode, OutputMode.Exclusive);
        await PlayToneAsync();
        WaitForMessage("Headphones is in use by another program. Playing in shared mode.");

        _capture.Devices = [Speakers, Headphones with { IsTaken = true }];
        _capture.SimulateError("The other program has it now.");

        WaitForMessage("No output device could be opened. Check your output device.");
        Assert.Equal(PlayerState.Stopped, _nowPlaying.Current.State);
    }

    // ------------------------------------------------------------------ one sample rate for all

    private static (ComboBox Rate, CheckBox OnlyHigher, TextBlock Note) ResamplingOf(Window preferences) =>
        (Part<ComboBox>(preferences, "ResampleTo"), Part<CheckBox>(preferences, "ResampleOnlyHigher"), Part<TextBlock>(preferences, "ResampleNote"));

    [AvaloniaFact]
    public void A_rate_to_resample_to_can_be_chosen_in_exclusive_mode_only_and_shared_mode_says_why()
    {
        var (preferences, picker) = OpenPlayerTab(offersExclusive: true);
        WaitForLines(picker, "Default device", "Speakers", "Headphones");
        var (rate, onlyHigher, note) = ResamplingOf(preferences);
        Assert.Equal(["Off", "44.1 kHz", "48 kHz", "96 kHz", "192 kHz"], LinesOf(rate));
        Assert.Equal((0, false, false, true), (rate.SelectedIndex, rate.IsEnabled, onlyHigher.IsEnabled, note.IsVisible));
        Assert.Equal("Only in exclusive mode: in shared mode the system sets the rate.", note.Text);

        ModeOf(preferences).SelectedIndex = Exclusive;
        Assert.Equal((true, false, false), (rate.IsEnabled, onlyHigher.IsEnabled, note.IsVisible));
        rate.SelectedIndex = 3;
        Assert.True(onlyHigher.IsEnabled);

        ModeOf(preferences).SelectedIndex = Shared;
        Assert.Equal((3, false, false, true), (rate.SelectedIndex, rate.IsEnabled, onlyHigher.IsEnabled, note.IsVisible)); // the choice is kept
    }

    [AvaloniaFact]
    public async Task The_rate_applies_to_what_plays_and_holds_at_the_next_start()
    {
        _settings.Set(NowPlayingSettings.OutputDevice, Speakers.Device);
        _settings.Set(NowPlayingSettings.OutputMode, OutputMode.Exclusive);
        await PlayToneAsync();
        var (preferences, _) = OpenPlayerTab(offersExclusive: true);
        var (rate, onlyHigher, _) = ResamplingOf(preferences);

        void ApplyAndWaitFor(int expected)
        {
            Click(Part<Button>(preferences, "ApplyButton"));
            UiWaitUntil(() =>
            {
                _capture.Drain(new int[96]); // what plays is silenced before the device is opened again
                return _capture.Format == new AudioFormat(expected, 2, IsExclusive: true);
            }, $"it is open at {expected} Hz");
        }

        rate.SelectedIndex = 3;
        ApplyAndWaitFor(96000);
        onlyHigher.IsChecked = true; // the file has 48 kHz
        ApplyAndWaitFor(48000);
        rate.SelectedIndex = 1;
        ApplyAndWaitFor(44100);
        Assert.Equal(PlayerState.Playing, _nowPlaying.Current.State);
        foreach (var window in new[] { preferences, (Window)preferences.Owner! }) window.Close();
        ReopenSettings();

        Assert.Equal((44100, true), (_settings.Get(NowPlayingSettings.ResampleTo), _settings.Get(NowPlayingSettings.ResampleOnlyHigher)));
        (preferences, _) = OpenPlayerTab(offersExclusive: true);
        (rate, onlyHigher, _) = ResamplingOf(preferences);
        Assert.Equal((1, true, true), (rate.SelectedIndex, onlyHigher.IsChecked, onlyHigher.IsEnabled));
        await PlayToneAsync();
        Assert.Equal(new AudioFormat(44100, 2, IsExclusive: true), _capture.Format);
    }

    [AvaloniaTheory]
    [InlineData("12345")]
    [InlineData("-1")]
    [InlineData("\"96 kHz\"")]
    public async Task An_unknown_rate_in_the_settings_file_is_off(string json)
    {
        _settings.Set(NowPlayingSettings.OutputDevice, Speakers.Device);
        _settings.Set(NowPlayingSettings.OutputMode, OutputMode.Exclusive);
        _settings.Set(NowPlayingSettings.ResampleTo, 96000);
        await SpoilSettingAsync("player.output.resampleTo", json);

        await PlayToneAsync();
        var (preferences, _) = OpenPlayerTab(offersExclusive: true);

        Assert.Equal(new AudioFormat(48000, 2, IsExclusive: true), _capture.Format); // the file's own
        Assert.Equal(0, ResamplingOf(preferences).Rate.SelectedIndex);
    }

    [AvaloniaFact]
    public void Where_exclusive_mode_is_not_offered_no_rate_can_be_chosen()
    {
        var (preferences, _) = OpenPlayerTab(offersExclusive: false);

        Assert.DoesNotContain(preferences.GetVisualDescendants().OfType<Control>(), part => part.Name is "ResampleTo" or "ResampleOnlyHigher" or "ResampleNote");
    }

    // ------------------------------------------------------------------ a larger buffer

    private static (CheckBox IsLarger, NumericUpDown Length) BufferOf(Window preferences) =>
        (Part<CheckBox>(preferences, "LargerBuffer"), Part<NumericUpDown>(preferences, "LargerBufferLength"));

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_larger_buffer_counts_for_what_plays_and_is_saved(bool offersExclusive)
    {
        await PlayToneAsync();
        var (preferences, _) = OpenPlayerTab(offersExclusive: offersExclusive);
        var main = (Window)preferences.Owner!;
        var (isLarger, length) = BufferOf(preferences);
        Assert.Equal((false, 10m, 2m, 30m, false), (isLarger.IsChecked, length.Value, length.Minimum, length.Maximum, length.IsEffectivelyEnabled));
        Assert.Equal(TimeSpan.FromSeconds(1), _engine.BufferLength);

        isLarger.IsChecked = true;
        Assert.True(length.IsEffectivelyEnabled);
        length.Value = 25;
        Click(Part<Button>(preferences, "ApplyButton"));
        UiWaitUntil(() => _engine.BufferLength == TimeSpan.FromSeconds(25), "it is that long");
        Assert.Equal(PlayerState.Playing, _nowPlaying.Current.State);

        isLarger.IsChecked = false;
        Click(Part<Button>(preferences, "ApplyButton"));
        UiWaitUntil(() => _engine.BufferLength == TimeSpan.FromSeconds(1), "it is as before");
        isLarger.IsChecked = true;
        Click(Part<Button>(preferences, "SaveButton"));
        main.Close();
        _nowPlaying.SetBufferLength(TimeSpan.FromSeconds(1));
        ReopenSettings();

        Assert.Equal((true, 25.0), (_settings.Get(NowPlayingSettings.LargerBuffer), _settings.Get(NowPlayingSettings.LargerBufferLength)));
        UiWaitUntil(() => _engine.BufferLength == TimeSpan.FromSeconds(25), "it is that long after a restart");
    }

    [AvaloniaTheory]
    [InlineData("0", 2)]
    [InlineData("-7", 2)]
    [InlineData("1e9", 30)]
    [InlineData("\"long\"", 10)]
    public async Task A_length_out_of_range_in_the_settings_file_is_brought_into_it(string json, int seconds)
    {
        _settings.Set(NowPlayingSettings.LargerBuffer, true);
        _settings.Set(NowPlayingSettings.LargerBufferLength, 20);
        await SpoilSettingAsync("player.output.largerBufferLength", json);

        UiWaitUntil(() => _engine.BufferLength == TimeSpan.FromSeconds(seconds), $"it is {seconds} s long");
        var (preferences, _) = OpenPlayerTab();
        Assert.Equal(seconds, BufferOf(preferences).Length.Value);
    }

    [AvaloniaFact]
    public void Every_control_of_the_tab_can_be_reached_with_the_tab_key_and_is_in_view_then()
    {
        _settings.Set(NowPlayingSettings.LargerBuffer, true);
        var (preferences, picker) = OpenPlayerTab(offersExclusive: true);
        var page = picker.FindAncestorOfType<ScrollViewer>()!;
        Assert.True(page.Extent.Height > page.Viewport.Height, "it is all in view anyway");
        var reached = new List<string?>();
        picker.Focus();
        for (var i = 0; i < 40; i++)
        {
            Press(preferences, Key.Tab);
            Dispatcher.UIThread.RunJobs();
            if (preferences.FocusManager!.GetFocusedElement() is not Control focused || !page.IsVisualAncestorOf(focused)) continue;
            var top = focused.TranslatePoint(default, page)!.Value.Y;
            Assert.True(top >= -0.5 && top + focused.Bounds.Height <= page.Bounds.Height + 0.5, $"{focused.Name} is out of view");
            reached.Add(focused.Name);
            reached.Add(focused.FindAncestorOfType<NumericUpDown>()?.Name);
        }

        Assert.Superset(new HashSet<string?> { "LargerBuffer", "LargerBufferLength", "SmoothFades", "Crossfade", "LogarithmicVolume", "EqualiserButton", "OutputMode" }, reached.ToHashSet());
    }

    private async Task SpoilSettingAsync(string key, string json)
    {
        _viewModel.Dispose();
        _settings.Dispose();
        var file = Directory.GetFiles(SettingsFolder).Single(path => File.ReadAllText(path).Contains(key, StringComparison.Ordinal) && path.EndsWith(".json", StringComparison.Ordinal));
        var saved = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken))!;
        Assert.True(Replace(saved, key, json));
        await File.WriteAllTextAsync(file, saved.ToJsonString(), TestContext.Current.CancellationToken);
        ReopenSettings();
    }

    private static bool Replace(System.Text.Json.Nodes.JsonNode node, string key, string json)
    {
        if (node is not System.Text.Json.Nodes.JsonObject all) return false;
        if (!all.ContainsKey(key)) return all.Any(each => each.Value is { } value && Replace(value, key, json));
        all[key] = System.Text.Json.Nodes.JsonNode.Parse(json);
        return true;
    }

    // ------------------------------------------------------------------ the message

    private const string Missing = "Gone was not found. Playing on the default device.";

    [AvaloniaFact]
    public async Task A_missing_device_is_said_once_at_each_start_and_the_choice_is_kept()
    {
        _settings.Set(NowPlayingSettings.OutputDevice, new AudioDevice("9", "Gone"));
        await PlayToneAsync();
        UiWaitUntil(() => _viewModel.Message.IsVisible, "the message shows");
        Assert.Equal(Missing, _viewModel.Message.Text);
        Assert.Equal(PlayerState.Playing, _nowPlaying.Current.State);

        _viewModel.Message.DismissCommand.Execute(null);
        await PlayToneAsync("another.wav");
        UiWaitUntil(() => _nowPlaying.Current.Playing?.Entry.Path.EndsWith("another.wav", StringComparison.Ordinal) == true, "the other plays");
        Dispatcher.UIThread.RunJobs();
        Assert.False(_viewModel.Message.IsVisible);

        _nowPlaying.Stop();
        UiWaitUntil(() => _nowPlaying.Current.State == PlayerState.Stopped, "it has stopped");
        _nowPlaying.Play();
        UiWaitUntil(() => _viewModel.Message.IsVisible, "the message shows again");
        Assert.Equal(new AudioDevice("9", "Gone"), _settings.Get(NowPlayingSettings.OutputDevice));

        _settings.Set(NowPlayingSettings.OutputDevice, null);
        UiWaitUntil(() =>
        {
            _capture.Drain(new float[96]); // what plays is silenced before it moves
            return !_viewModel.Message.IsVisible;
        }, "it plays where it should");
    }

    [AvaloniaFact]
    public async Task With_a_file_that_was_passed_over_both_are_said_and_a_scan_does_not_hide_them()
    {
        _settings.Set(NowPlayingSettings.OutputDevice, new AudioDevice("9", "Gone"));
        await PlayToneAsync();
        UiWaitUntil(() => _viewModel.Message.IsVisible, "the message shows");
        _viewModel.Message.ShowNote("a scan has ended");
        Assert.Equal(Missing, _viewModel.Message.Text);

        await _viewModel.OpenCommand.ExecuteAsync(Path.Combine(_folder, "missing.flac"));
        UiWaitUntil(() => _viewModel.Message.Text.Contains("missing.flac", StringComparison.Ordinal), "the failure shows");
        Assert.EndsWith(" " + Missing, _viewModel.Message.Text, StringComparison.Ordinal);
        _viewModel.Message.DismissCommand.Execute(null);

        Assert.False(_viewModel.Message.IsVisible);
        _viewModel.Message.ShowNote("a scan has ended");
        Assert.Equal("a scan has ended", _viewModel.Message.Text);
    }

    private const string Lost = "Headphones was disconnected. Playback is paused.";

    private void WaitForMessage(string text) => UiWaitUntil(() => _viewModel.Message is { IsVisible: true } message && message.Text == text, text);

    [AvaloniaFact]
    public async Task A_lost_device_is_said_until_it_plays_again_and_then_that_it_was_not_found()
    {
        _settings.Set(NowPlayingSettings.OutputDevice, Headphones.Device);
        await PlayToneAsync();
        _capture.SimulateUnplugged(Headphones);
        WaitForMessage(Lost);
        Assert.Equal(PlayerState.Paused, _nowPlaying.Current.State);
        _viewModel.Message.ShowNote("a scan has ended");
        Assert.Equal(Lost, _viewModel.Message.Text);

        _nowPlaying.Play();
        WaitForMessage("Headphones was not found. Playing on the default device.");

        _capture.SimulateUnplugged(Speakers); // now there is none
        _nowPlaying.Pause();
        UiWaitUntil(() => _capture.Format == default && _nowPlaying.Current.State == PlayerState.Paused, "it is paused");
        _nowPlaying.Play();
        WaitForMessage("No output device is available. Playback is paused.");

        _capture.Devices = [Speakers, Headphones];
        _nowPlaying.Play();
        UiWaitUntil(() => !_viewModel.Message.IsVisible, "it plays where it should");
        Assert.Equal(PlayerState.Playing, _nowPlaying.Current.State);
    }

    [AvaloniaFact]
    public async Task A_lost_device_that_is_back_but_in_use_keeps_the_place_and_says_that_it_cannot_be_opened()
    {
        _settings.Set(NowPlayingSettings.OutputDevice, Headphones.Device);
        await PlayToneAsync();
        _nowPlaying.Seek(TimeSpan.FromSeconds(12));
        UiWaitUntil(() => _nowPlaying.Current.Position == TimeSpan.FromSeconds(12), "it is at the position");
        _capture.SimulateUnplugged(Headphones);
        WaitForMessage(Lost);
        var place = _nowPlaying.Current.Position;
        _capture.Devices = [Speakers, Headphones with { IsTaken = true }];

        _nowPlaying.Play();

        WaitForMessage("No output device could be opened. Check your output device.");
        Assert.Equal((PlayerState.Paused, place), (_nowPlaying.Current.State, _nowPlaying.Current.Position));
    }

    [AvaloniaFact]
    public async Task A_device_in_use_that_is_chosen_while_paused_keeps_the_place_and_says_that_it_cannot_be_opened()
    {
        await PlayToneAsync();
        _nowPlaying.Pause();
        _nowPlaying.Seek(TimeSpan.FromSeconds(12));
        UiWaitUntil(() => _nowPlaying.Current is { State: PlayerState.Paused, Position.TotalSeconds: 12 }, "it is paused at the position");
        _capture.Devices = [Speakers, Headphones with { IsTaken = true }];

        _settings.Set(NowPlayingSettings.OutputDevice, Headphones.Device);

        WaitForMessage("No output device could be opened. Check your output device.");
        Assert.Equal((PlayerState.Paused, TimeSpan.FromSeconds(12)), (_nowPlaying.Current.State, _nowPlaying.Current.Position));
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_message_about_a_lost_device_goes_away_when_it_is_dismissed_or_playback_stops(bool isDismissed)
    {
        _settings.Set(NowPlayingSettings.OutputDevice, Headphones.Device);
        await PlayToneAsync();
        _capture.SimulateUnplugged(Headphones);
        WaitForMessage(Lost);

        if (isDismissed)
        {
            _viewModel.Message.DismissCommand.Execute(null);
            _nowPlaying.Seek(TimeSpan.FromSeconds(12)); // it is still paused, and lost
            UiWaitUntil(() => _nowPlaying.Current.Position == TimeSpan.FromSeconds(12), "it is at the position");
        }
        else
        {
            _nowPlaying.Stop();
            UiWaitUntil(() => _nowPlaying.Current.State == PlayerState.Stopped, "it has stopped");
        }

        Dispatcher.UIThread.RunJobs();
        Assert.False(_viewModel.Message.IsVisible);
    }

    [AvaloniaFact]
    public async Task Another_failure_of_the_output_keeps_its_own_message()
    {
        _settings.Set(NowPlayingSettings.OutputDevice, Headphones.Device);
        await PlayToneAsync();
        UiWaitUntil(() =>
        {
            if (!_capture.HasFailed) _capture.SimulateError("the driver gave up"); // also when it is opened once more
            return _viewModel.Message.IsVisible;
        }, "the message shows");
        Assert.Equal("The output device failed. Check your output device.", _viewModel.Message.Text);
        Assert.Equal(PlayerState.Stopped, _nowPlaying.Current.State);
    }
}
