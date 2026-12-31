using Kitara.Audio;
using Kitara.Settings.Tests;

namespace Kitara.Playback.Tests;

/// <summary>The cut before the player closes the output while something is heard. How long it waits for that goes by a clock that only the test moves.</summary>
public sealed class ClosingTests : FadeTestBase
{
    private readonly FakeTime _closingTime;
    private Task? _closing;

    public ClosingTests(Files files) : this(files, new FakeTime()) { }

    private ClosingTests(Files files, FakeTime closingTime) : base(files, closingTime) => _closingTime = closingTime;

    public override void Dispose()
    {
        // Whatever has failed, the player gets past its wait.
        _closing ??= Task.Run(_player.Dispose);
        while (!_closing.Wait(1)) _closingTime.Advance(TimeSpan.FromMilliseconds(50));
        base.Dispose();
    }

    [Fact]
    public async Task Closing_the_player_while_a_file_plays_is_a_cut_of_5_ms()
    {
        await PlayAsync();
        await BeginClosingAsync();

        // However late the device is by a real clock, the player waits for the cut.
        await Task.Delay(150, TestContext.Current.CancellationToken);
        Assert.NotEqual(default, _capture.Format);
        ListenToSilence();
        await EndClosingAsync();

        Assert.Equal(0, _last.Gain);
        Assert.InRange(_heard.Count - Rate, RampFrames - 1, RampFrames);
        Assert.Equal(default, _capture.Format);
    }

    [Fact]
    public async Task A_device_that_takes_no_sound_holds_up_closing_for_50_ms_only()
    {
        await PlayAsync();
        await BeginClosingAsync();

        _closingTime.Advance(TimeSpan.FromMilliseconds(49));
        await Task.Delay(150, TestContext.Current.CancellationToken);
        Assert.NotEqual(default, _capture.Format);
        _closingTime.Advance(TimeSpan.FromMilliseconds(1));

        await EndClosingAsync();
        Assert.Equal(default, _capture.Format);
        Assert.Equal(Rate, _heard.Count);
    }

    [Fact]
    public async Task A_start_on_another_device_cuts_what_still_fades_out_without_a_click()
    {
        var gone = new AudioDevice("9", "Gone");
        _player.SetOutputDevice(gone);
        await PlayAsync();
        Do(player => player.Stop(), PlayerState.Stopped);
        var back = new CaptureDevice(gone, Rate);
        _capture.Devices = [_speakers, back];

        WaitUntil(() => _output.HasFrames(4 * RampFrames), "there is enough to fall silent with");
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _breaking.FadingOut = asked.SetResult;

        _player.Play();
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken); // else the test takes the whole fade before the player gets to it
        ListenToSilence();
        WaitUntil(() => _player.Current.State == PlayerState.Playing, "it plays");

        Assert.Equal(back, _capture.OpenDevice);
        Assert.InRange(_heard.Count, Rate, Rate + RampFrames); // not the fade of a stop
    }

    /// <summary>Disposes the player on another thread, until the cut was asked for, with enough in the deck to hear all of it.</summary>
    private async Task BeginClosingAsync()
    {
        WaitUntil(() => _output.HasFrames(4 * RampFrames), "there is enough to fall silent with");
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _breaking.FadingOut = asked.SetResult;
        _closing = Task.Run(_player.Dispose, TestContext.Current.CancellationToken);
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
    }

    private Task EndClosingAsync() => _closing!.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
}
