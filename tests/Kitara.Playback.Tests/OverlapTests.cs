using Kitara.Audio;

namespace Kitara.Playback.Tests;

/// <summary>A command while two files are heard at once must leave the new one playing, without a click on either side.</summary>
public sealed class OverlapTests : OverlapTestBase
{
    [Fact]
    public async Task The_new_file_is_the_open_one_from_the_start_of_the_overlap()
    {
        await PlayIntoOverlapAsync(0.01);

        Assert.Equal((PlayerState.Playing, TimeSpan.FromSeconds(8), 1), (_player.Current.State, _player.Current.Duration, _player.Current.JoinCount));
        Assert.InRange(_player.Current.Position, TimeSpan.Zero, TimeSpan.FromSeconds(0.1));
        ListenTo(Start + (Rate / 2));
        AssertGains(_heard[Start + (Rate / 4)], 0.6, 0.4); // 0.75 and 0.5, divided by their sum
        ListenTo(Length + Rate);
        AssertGains(_heard[Start - 1], 1, 0);
        AssertGains(_heard[Length], 0, 1);
        AssertNoClick();
        Assert.DoesNotContain(_recorder.Seen, seen => seen.Snapshot.HasEnded);
    }

    [Fact]
    public async Task A_pause_fades_both_out_and_play_goes_on_with_both()
    {
        _player.SetSmoothFades(false); // shorter ones, that end well within the overlap
        await PlayIntoOverlapAsync(0.1);
        _player.Pause();
        WaitUntil(() => _player.Current.State == PlayerState.Paused, "it fades out");
        ListenUntil(() => _heard[^1] == (0, 0), "it is silent");
        WaitUntil(() => _capture.IsFadedOut, "it is paused");
        _player.Play();
        ListenUntil(() => _heard[^1] != (0, 0), "it plays again");
        ListenTo(_heard.Count + (Rate / 5));

        // As far on in the overlap as the new file is, now that the fade in is over.
        var overlap = _engine.Position.TotalSeconds;
        var (old, rising) = (1 - overlap, Math.Min(1, overlap / 0.5));
        AssertGains(_heard[^1], old / (old + rising), rising / (old + rising));
        ListenTo(_heard.Count + Rate);
        AssertGains(_heard[^1], 0, 1);
        AssertNoClick();
    }

    [Fact]
    public async Task A_stop_fades_both_out()
    {
        await PlayIntoOverlapAsync();

        _player.Stop();
        WaitUntil(() => _player.Current.State == PlayerState.Stopped, "it fades out");
        ListenUntil(() => _heard[^1] == (0, 0), "it is silent");

        AssertNoClick();
        Assert.Equal((0, 0), _heard[^1]);
        Assert.False(_recorder.Seen[^1].Snapshot.HasEnded);
    }

    [Fact]
    public async Task Another_file_takes_over_from_both()
    {
        await PlayIntoOverlapAsync();

        await _player.OpenAsync(_other);
        ListenTo(Length + Rate);

        AssertNoClick();
        AssertGains(_heard[^1], 1, 1);
        Assert.Equal((PlayerState.Playing, _other), (_player.Current.State, _player.Current.Path));
    }

    [Fact]
    public async Task A_seek_is_one_in_the_new_file_and_ends_the_old_one()
    {
        await PlayIntoOverlapAsync();

        _player.Seek(TimeSpan.FromSeconds(5));
        WaitUntil(() => _player.Current.Position == TimeSpan.FromSeconds(5), "the place is found");
        ListenUntil(() => _heard[^1] == (0, Level), "only the new one is heard");

        Assert.True(_heard.Count < Length - 4800, "the old one was heard to its end");
        AssertNoClick();
        Assert.Equal(_new, _player.Current.Path);
        WaitUntil(() => _player.Current.Position > TimeSpan.FromSeconds(5), "it plays there");
    }

    [Fact]
    public async Task Volume_and_mute_scale_both()
    {
        _player.SetVolume(0.5);
        await PlayIntoOverlapAsync();
        var overlap = (_heard.Count - 1 - Start) / (double)Rate;
        var (old, rising) = (1 - overlap, overlap / 0.5);
        AssertGains(_heard[^1], 0.5 * old / (old + rising), 0.5 * rising / (old + rising));

        _player.SetVolume(0);
        ListenTo(_heard.Count + (Rate / 5));
        Assert.Equal((0, 0), _heard[^1]);
        _player.SetVolume(1);
        ListenTo(Length + 480);

        AssertGains(_heard[^1], 0, 1);
        AssertNoClick();
    }

    [Fact]
    public async Task The_file_after_the_new_one_is_ready_once_the_old_one_is_silent()
    {
        await PlayIntoOverlapAsync();

        var ready = _player.PrepareNextAsync(_other, Overlap);
        ListenTo(Length - 480);
        Assert.False(ready.IsCompleted);
        ListenTo(Length);
        WaitUntil(() => ready.IsCompleted, "it is ready");
        Assert.Null(await ready);
        ListenTo(Start + (8 * Rate));

        AssertNoClick();
        AssertGains(_heard[Start + (7 * Rate) - 1], 0, 1);
        AssertGains(_heard[Start + (7 * Rate) + (Rate / 2)], 2 / 3.0, 1); // 0.5 of one that is not on the left, and all of one on both sides
        WaitUntil(() => _player.Current.Path == _other, "it plays");
    }

    [Fact]
    public async Task A_file_shorter_than_two_periods_that_began_in_an_overlap_overlaps_the_next_for_what_is_left_of_it()
    {
        // It is long enough to have the next one prepared, but there is no room for that until the old one is silent.
        var brief = Write("brief.wav", 5, 0, 1);
        var crossfade = new Crossfade(TimeSpan.FromSeconds(1.5), TimeSpan.Zero);
        var next = new Crossfade(TimeSpan.FromSeconds(4), TimeSpan.Zero);
        await _player.OpenAsync(_old);
        Assert.Null(await _player.PrepareNextAsync(brief, crossfade));
        const int Begun = Length - (Rate * 3 / 2), Due = Begun + Rate, Ends = Begun + (5 * Rate);
        ListenTo(Begun + 480);
        WaitUntil(() => _player.Current.Path == brief, "it plays");

        var ready = _player.PrepareNextAsync(Write("last.wav", 8, 1, 0), next);
        ListenTo(Length - 480);
        Assert.True(_heard.Count > Due && !ready.IsCompleted);
        ListenTo(Length);
        WaitUntil(() => ready.IsCompleted, "there is room for it");
        ListenTo(Ends + Rate);

        AssertNoClick();
        var start = _heard.FindIndex(Length, heard => heard.Left > 0);
        Assert.InRange(start, Length, Ends - 1);
        AssertGains(_heard[(start + Ends) / 2], 2 / 3.0, 1 / 3.0); // all of the new one and half of the old, divided by their sum
        AssertGains(_heard[Ends], 1, 0);
    }

    [Fact]
    public async Task A_next_file_that_is_held_until_the_overlap_has_begun_has_the_rest_of_it()
    {
        await _player.OpenAsync(_old);
        Assert.Null(await _player.PrepareNextAsync(_new, Overlap));
        await _player.HoldNextAsync();
        ListenTo(Start + (Rate / 2));
        Assert.Equal((Level, 0f), _heard[^1]);

        var lets = _counting.Lets;
        _player.LetNextStart(Overlap);
        WaitUntil(() => _counting.Lets > lets, "it may start");
        ListenTo(Length + Rate);

        AssertNoClick();
        var start = _heard.FindIndex(heard => heard.Right > 0);
        Assert.InRange(start, Start + (Rate / 2), Start + (Rate * 3 / 4));
        var (old, rising) = (0.5, Math.Min(1, (Length - start) / 2.0 / (Rate / 2))); // halfway through what is left
        AssertGains(_heard[(start + Length) / 2], old / Math.Max(1, old + rising), rising / Math.Max(1, old + rising));
        AssertGains(_heard[start + (Rate / 2)], 0, 1);
    }

    [Fact]
    public async Task A_next_file_that_cannot_open_leaves_the_old_one_whole()
    {
        await _player.OpenAsync(_old);
        Assert.NotNull(await _player.PrepareNextAsync(_new + ".gone", Overlap));

        ListenUntil(() => _player.Current.HasEnded, "it has ended");

        Assert.Equal(Length, _heard.Count);
        Assert.All(_heard.Skip(480), heard => Assert.Equal((Level, 0f), heard));
    }
}
