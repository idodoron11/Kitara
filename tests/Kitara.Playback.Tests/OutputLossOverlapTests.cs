using Kitara.Audio;

namespace Kitara.Playback.Tests;

/// <summary>The device is lost while two files are heard, or one is about to start beside the other.</summary>
public sealed class OutputLossOverlapTests : OverlapTestBase
{
    private void WaitForPause()
    {
        WaitUntil(() => _player.Current is { State: PlayerState.Paused, OutputLoss.Device: "Headphones" }, "it is paused");
        Assert.Equal(default, _capture.Format);
    }

    [Fact]
    public async Task The_chosen_device_pauses_the_new_file_at_its_own_place()
    {
        MoveTo(_headphones);
        await PlayIntoOverlapAsync();
        var heard = _heard.Count - Start;

        _capture.SimulateUnplugged(_headphones);

        WaitForPause();
        Assert.Equal((_new, 1, null), (_player.Current.Path, _player.Current.JoinCount, _player.Current.LastError));
        Assert.Equal(heard / (double)Rate, _player.Current.Position.TotalSeconds, 1.0 / Rate);
        var from = _heard.Count;
        _player.Play();
        ListenTo(from + Rate);
        AssertGains(_heard[^1], 0, 1); // the old one was given up
        File.Delete(_old); // and is closed
    }

    [Fact]
    public async Task A_crossfade_goes_on_with_the_next_default_device()
    {
        await PlayIntoOverlapAsync();
        var lost = _heard.Count;
        _capture.SimulateUnplugged(_speakers, nextDefault: _headphones);
        WaitUntil(() => _counting.Moves == 1, "it has moved");
        ListenTo(Start + (2 * Rate));

        for (var i = lost + (Rate / 20); i < _heard.Count; i++)
        {
            double at = (double)(i - Start) / Rate, old = Math.Max(0, 1 - at), rising = Math.Min(1, at * 2), sum = Math.Max(1, old + rising);
            AssertGains(_heard[i], old / sum, rising / sum);
        }

        Assert.Equal((PlayerState.Playing, _new, null), (_player.Current.State, _player.Current.Path, _player.Current.OutputLoss));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_skip_that_is_about_to_crossfade_goes_to_the_new_file(bool isChosen)
    {
        if (isChosen) MoveTo(_headphones);
        await _player.OpenAsync(_old);
        ListenTo(Rate / 2);
        await _player.OpenAsync(_new, Overlap); // not a frame is heard before the loss

        if (isChosen)
        {
            _capture.SimulateUnplugged(_headphones);
            WaitForPause();
            Assert.Equal((_new, TimeSpan.Zero), (_player.Current.Path, _player.Current.Position));
            _player.Play();
        }
        else
        {
            _capture.SimulateUnplugged(_speakers, nextDefault: _headphones);
            WaitUntil(() => _capture.OpenDevice == _headphones, "it has moved");
        }

        ListenTo(_heard.Count + (2 * Rate));
        AssertGains(_heard[^1], 0, 1);
        Assert.Equal((PlayerState.Playing, _new, null), (_player.Current.State, _player.Current.Path, _player.Current.LastError));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_file_that_waits_to_follow_still_does(bool overlaps)
    {
        MoveTo(_headphones);
        await _player.OpenAsync(_old);
        Assert.Null(await _player.PrepareNextAsync(_new, overlaps ? Overlap : null));
        ListenTo(Rate / 2);
        _capture.SimulateUnplugged(_headphones);
        WaitForPause();

        var lets = _counting.Lets;
        _player.Play();
        WaitUntil(() => _counting.Lets > lets, "the new one is ready again"); // as it is long before that on a device
        ListenTo(4 * Rate);
        WaitUntil(() => _player.Current.Path == _new, "the new one is the open one");

        var start = overlaps ? Start : Length;
        AssertGains(_heard[start - 2], 1, 0); // a position is good to one frame
        AssertGains(_heard[start + (3 * Rate / 2)], 0, 1);
        Assert.Equal((_new, 1), (_player.Current.Path, _player.Current.JoinCount));
    }
}
