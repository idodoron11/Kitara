using Kitara.Audio;

namespace Kitara.Playback.Tests;

/// <summary>Another device while two files are heard, or one is about to follow or to start beside the other.</summary>
public sealed class OutputDeviceOverlapTests : OverlapTestBase
{
    private const int Cut = Rate / 200;

    [Theory]
    [InlineData(0.1)]
    [InlineData(0.7)]
    public async Task A_crossfade_goes_on(double seconds)
    {
        await PlayIntoOverlapAsync(seconds);
        var moved = _heard.Count;
        MoveTo(_headphones);
        ListenTo(Start + (2 * Rate));

        AssertNoClick(cuts: 2);
        // Where nothing cuts, both are as they would have been.
        for (var i = moved + Rate / 20; i < _heard.Count; i++)
        {
            double at = (double)(i - Start) / Rate, old = Math.Max(0, 1 - at), rising = Math.Min(1, at * 2), sum = Math.Max(1, old + rising);
            AssertGains(_heard[i], old / sum, rising / sum);
        }

        Assert.Equal(_new, _player.Current.Path);
        File.Delete(_old); // it is closed
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_file_that_waits_to_follow_still_does(bool overlaps)
    {
        await _player.OpenAsync(_old);
        Assert.Null(await _player.PrepareNextAsync(_new, overlaps ? Overlap : null));
        ListenTo(Rate / 2);

        MoveTo(_headphones);
        ListenTo(4 * Rate);
        WaitUntil(() => _player.Current.Path == _new, "the new one is the open one");

        var start = overlaps ? Start : Length;
        AssertGains(_heard[start - 1], 1, 0);
        AssertGains(_heard[start + (3 * Rate / 2)], 0, 1);
        Assert.Equal((_new, 1), (_player.Current.Path, _player.Current.JoinCount));
    }

    [Fact]
    public async Task A_skip_that_waits_for_an_earlier_crossfade_to_be_cut_starts_after_it()
    {
        await PlayIntoOverlapAsync();
        var asked = _player.OpenAsync(_other, Overlap); // the old one is cut first, which nobody hears yet
        await asked;

        MoveTo(_headphones);
        ListenUntil(() => _counting.Starts > 0, "it starts");
        ListenTo(_heard.Count + (3 * Rate / 2));

        AssertNoClick(cuts: 3);
        AssertGains(_heard[^1], 1, 1);
        Assert.Equal((PlayerState.Playing, _other), (_player.Current.State, _player.Current.Path));
    }

    [Fact]
    public async Task A_skip_that_is_about_to_start_still_does()
    {
        await _player.OpenAsync(_old);
        ListenTo(Rate / 2);
        await _player.OpenAsync(_new, Overlap); // not a frame is heard until the move

        MoveTo(_headphones);
        ListenTo(_heard.Count + (3 * Rate / 2));

        AssertNoClick(cuts: 3);
        AssertGains(_heard[^1], 0, 1);
        Assert.Equal((PlayerState.Playing, _new), (_player.Current.State, _player.Current.Path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_old_file_whose_disk_stalled_until_then_does_not_hold_the_new_one_up(bool isStuck)
    {
        await _player.OpenAsync(Write("long.wav", 30, 1, 0));
        ListenTo(Rate / 2);
        await _player.OpenAsync(_new, Overlap with { Period = TimeSpan.FromSeconds(4) });
        ListenTo(Rate);
        WaitUntil(() => _player.Current.Path == _new, "the new one is the open one");
        _output.Stall(0, isStuck);

        MoveTo(_headphones);
        var moved = _heard.Count;
        ListenTo(moved + (4 * Rate));

        Assert.All(_heard.Skip(moved + (2 * Cut)), heard => Assert.True(heard.Right > 0));
        AssertGains(_heard[^1], 0, 1);
        Assert.Equal((PlayerState.Playing, _new), (_player.Current.State, _player.Current.Path));
        Assert.Null(_player.Current.LastError);
    }
}
