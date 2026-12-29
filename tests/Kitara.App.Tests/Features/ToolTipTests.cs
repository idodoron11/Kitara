using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.App.Controls;
using Kitara.App.Features.Equaliser;
using Kitara.App.Features.NowPlaying;
using Kitara.Audio.Tests;
using Kitara.Fields;
using Kitara.Library;
using Kitara.Platform;
using Kitara.Playback;
using Kitara.Tags.Tests;

namespace Kitara.App.Tests.Features;

/// <summary>
/// Where tooltips open. One over the pointer takes the click meant for the control below it. These windows keep
/// their tooltips inside them, as the screen does with those of a maximised window.
/// </summary>
public sealed class ToolTipTests : MainWindowTestBase
{
    /// <summary>Rests the pointer at a place on the control until its tooltip is open.</summary>
    private static void ShowTip(TopLevel window, Control control, Point place)
    {
        window.MouseMove(place);
        ToolTip.SetIsOpen(control, true); // as it does by itself after a moment
        for (var i = 0; i < 3; i++) // it is laid out, put in its place and drawn
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }

        Assert.True(ToolTip.GetIsOpen(control), control.Name);
    }

    private static void AssertTakesThePress(TopLevel window, Control control, Point place)
    {
        ShowTip(window, control, place);
        var hit = window.InputHitTest(place) as Visual;
        Assert.True(hit is not null && control.IsVisualAncestorOf(hit), $"{control.Name}: a press at {place} goes to {hit}");
        ToolTip.SetIsOpen(control, false);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void A_second_click_on_shuffle_counts_with_the_tooltip_open()
    {
        var window = ShowWindow(HostOs.Windows);
        var button = Part<Button>(window, "ShuffleButton");
        Click(window, button);
        Assert.True(_settings.Get(NowPlayingSettings.Shuffle));
        ShowTip(window, button, CentreOf(window, button));

        Click(window, button);

        Assert.False(_settings.Get(NowPlayingSettings.Shuffle));
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(HostOs.Windows)]
    [InlineData(HostOs.MacOS)]
    public async Task No_buttons_tooltip_takes_the_press_from_it(HostOs os)
    {
        var window = ShowWindow(os);
        await _viewModel.OpenCommand.ExecuteAsync(TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 480_000));
        UiWaitUntil(() => _viewModel.PlayerBar.IsPlaying, "playing");
        _player.Pause();
        UiWaitUntil(() => !_viewModel.PlayerBar.IsPlaying, "paused");

        var buttons = window.GetVisualDescendants().OfType<Button>().Where(b => ToolTip.GetTip(b) is not null && b.IsEffectivelyVisible).ToList();

        Assert.Equal(os == HostOs.MacOS ? 7 : 9, buttons.Count); // the player bar's, and the menu and title buttons
        Assert.All(buttons, button => AssertTakesThePress(window, button, CentreOf(window, button)));
        Click(window, Part<Button>(window, "VolumeButton"));
        var mute = Part<Button>(VolumePopup(window), "MuteButton");
        var popup = TopLevel.GetTopLevel(mute)!;
        AssertTakesThePress(popup, mute, mute.TranslatePoint(new Point(mute.Bounds.Width / 2, mute.Bounds.Height / 2), popup)!.Value);
        window.Close();
    }

    [AvaloniaFact]
    public async Task No_equaliser_sliders_tooltip_takes_the_press_from_it()
    {
        var window = ShowWindow();
        await window.Commands.RunAsync("ViewEqualiser");
        Dispatcher.UIThread.RunJobs();
        var equaliser = window.OwnedWindows.OfType<EqualiserWindow>().Single();

        foreach (var slider in equaliser.GetVisualDescendants().OfType<Slider>())
        {
            foreach (var y in new[] { 3, slider.Bounds.Height / 2, slider.Bounds.Height - 3 }) // the ends of its range too
            {
                AssertTakesThePress(equaliser, slider, slider.TranslatePoint(new Point(slider.Bounds.Width / 2, y), equaliser)!.Value);
            }
        }

        window.Close();
    }

    [AvaloniaFact]
    public async Task The_tooltip_about_a_tracks_preset_does_not_cover_what_stands_beside_it()
    {
        TaggedMedia.Flac(_music, "own.flac", new TestTags(Title: "Own"));
        await AddMusicAsync(1);
        SetEqualiserName("Own", "Bass Booster");
        var window = ShowWindow();
        await window.Commands.RunAsync("ViewEqualiser");
        var equaliser = window.OwnedWindows.OfType<EqualiserWindow>().Single();
        var list = await _library.ReadTrackListAsync(new TrackListQuery([FieldCode.Title]), TestContext.Current.CancellationToken);
        await _nowPlaying.PlayNowAsync([list.TrackAt(0)], 0);
        var said = Part<TextBlock>(equaliser, "TrackPreset");
        UiWaitUntil(() => said.Text is not null && said.Bounds.Width > 0, "it says so");

        ShowTip(equaliser, said, CentreOf(equaliser, said));

        foreach (var name in new[] { "ResetButton", "TenBands", "FifteenBands" })
        {
            var control = Part<Control>(equaliser, name);
            Assert.True(equaliser.InputHitTest(CentreOf(equaliser, control)) is Visual hit && control.IsVisualAncestorOf(hit), name);
        }

        window.Close();
    }
}
