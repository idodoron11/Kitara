using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Kitara.App.Features.NowPlaying;
using Kitara.Audio.Tests;
using Kitara.Playback;

namespace Kitara.App.Tests.Features;

/// <summary>The <b>Preference</b> of the fades from the main window, measured at the capture output.</summary>
public sealed class SmoothFadesTests : MainWindowTestBase
{
    private const int Rate = 48000;

    private Task PlayToneAsync() => _viewModel.OpenCommand.ExecuteAsync(TestMedia.WriteToneWav(_folder, "tone.wav", Rate, 30 * Rate));

    /// <summary>How many frames are heard between a pause and silence.</summary>
    private int FramesToPause()
    {
        _nowPlaying.Pause();
        UiWaitUntil(() => _nowPlaying.Current.State == PlayerState.Paused, "it is paused");
        var frames = 0;
        var buffer = new float[480 * 2];
        UiWaitUntil(() =>
        {
            for (var got = 1; got > 0; frames += got) got = _capture.Drain(buffer);
            return _capture.IsFadedOut;
        }, "it is silent");
        return frames;
    }

    [AvaloniaFact]
    public async Task Fades_are_smooth_until_unticked_on_the_player_tab_which_applies_to_what_plays()
    {
        await PlayToneAsync();
        Assert.Equal(Rate / 2, FramesToPause());
        _nowPlaying.Play();
        UiWaitUntil(() => _nowPlaying.Current.State == PlayerState.Playing && _capture.Drain(new float[Rate / 2 * 2]) == Rate / 2, "it plays");
        var window = ShowWindow(sections: w => AllSections(w, English));
        var preferences = OpenPreferences(window);
        Part<TabControl>(preferences, "Tabs").SelectedIndex = 3;
        Dispatcher.UIThread.RunJobs();
        var check = Part<CheckBox>(preferences, "SmoothFades");
        Assert.True(check.IsChecked);

        check.IsChecked = false;
        Click(Part<Button>(preferences, "SaveButton"));

        Assert.InRange(FramesToPause(), 1, Rate / 200);
        ReopenSettings();
        Assert.False(_settings.Get(NowPlayingSettings.SmoothFades));
        window.Close();
    }
}
