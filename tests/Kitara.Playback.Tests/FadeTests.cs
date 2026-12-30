using Kitara.Audio;

namespace Kitara.Playback.Tests;

/// <summary>The fades of pause, stop, resume, a seek and a file replaced by another: how long, how loud and from where to where.</summary>
public sealed class FadeTests(FadeTestBase.Files files) : FadeTestBase(files)
{
    // ------------------------------------------------------------------ each fade

    [Theory]
    [InlineData(true, 500)]
    [InlineData(false, 80)]
    public async Task Stop_fades_out_on_its_curve(bool smooth, int milliseconds)
    {
        _player.SetSmoothFades(smooth);
        await PlayAsync();

        Do(player => player.Stop(), PlayerState.Stopped); // at once, though it is still heard

        Assert.Equal(TimeSpan.Zero, _player.Current.Position);
        var fade = ListenToSilence();
        Assert.Equal(Rate * milliseconds / 1000, fade.Length);
        AssertFallsAsTheCurve(fade);
        Assert.Empty(Listen(480));
    }

    [Fact]
    public async Task Pause_fades_out_on_its_curve_and_resume_fades_in_from_the_next_frame()
    {
        await PlayAsync();

        Do(player => player.Pause(), PlayerState.Paused);
        var fade = ListenToSilence();

        Assert.Equal(Rate / 2, fade.Length);
        AssertFallsAsTheCurve(fade);
        Assert.Empty(Listen(480));
        WaitUntil(() => _player.Current.Position == TimeSpan.FromSeconds(1.5), "the position is where it went silent");

        Do(player => player.Play(), PlayerState.Playing);
        var resumed = Listen(Rate / 2);
        Assert.Equal(FrameAt(TimeSpan.FromSeconds(1.5)), resumed[0].Frame);
        Assert.Equal(resumed.Select(heard => heard.Gain).Order(), resumed.Select(heard => heard.Gain));
        Assert.InRange(Array.FindIndex(resumed, heard => heard.Gain == 1), Rate * 24 / 100, Rate * 26 / 100);
    }

    [Fact]
    public async Task Without_smooth_fades_pause_takes_5_ms_and_resume_50()
    {
        _player.SetSmoothFades(false);
        await PlayAsync();

        Do(player => player.Pause(), PlayerState.Paused);

        Assert.InRange(ListenToSilence().Length, 1, RampFrames);
        WaitUntil(() => _player.Current.Position == TimeSpan.FromMilliseconds(1005), "the position is where it went silent");
        Do(player => player.Play(), PlayerState.Playing);
        var resumed = Listen(Rate / 10);
        Assert.Equal(FrameAt(TimeSpan.FromMilliseconds(1005)), resumed[0].Frame);
        Assert.InRange(Array.FindIndex(resumed, heard => heard.Gain == 1), Rate * 49 / 1000, Rate * 51 / 1000);
    }

    [Theory]
    [InlineData(true, Rate / 2)]
    [InlineData(false, RampFrames)]
    public async Task Another_file_starts_in_full_once_the_one_that_plays_has_faded_out(bool smooth, int frames)
    {
        _player.SetSmoothFades(smooth);
        await PlayAsync();

        await PlayFileAsync(1);

        Assert.Equal((PlayerState.Playing, _files.Paths[1], TimeSpan.Zero), (_player.Current.State, _player.Current.Path, _player.Current.Position));
        var fade = ListenToSilence();
        Assert.Equal(frames, fade.Length);
        Assert.All(fade.SkipLast(1), heard => Assert.Equal(0, heard.File));
        if (smooth) AssertFallsAsTheCurve(fade);
        var from = _heard.Count;
        ListenUntil(() => _heard.Count >= from + 4800, "the new file plays");
        Assert.Equal(Enumerable.Range(0, 4800).Select(i => new Heard(1, i, 1)), _heard.Skip(from).Take(4800));
        WaitUntil(() => _player.Current.Position >= TimeSpan.FromSeconds(0.1), "the position is the new file's");
    }

    [Fact]
    public async Task Another_file_starts_at_once_while_paused()
    {
        await PlayAsync();
        Do(player => player.Pause(), PlayerState.Paused);
        ListenToSilence();
        WaitUntil(() => _player.Current.Position == TimeSpan.FromSeconds(1.5), "the pause is over");

        await PlayFileAsync(1);

        Assert.Equal(new Heard(1, 0, 1), Listen(480)[0]);
    }

    [Theory]
    [InlineData(PlayerState.Paused)]
    [InlineData(PlayerState.Stopped)]
    public async Task Another_file_does_not_wait_for_the_rest_of_a_pause_or_a_stop(PlayerState state)
    {
        await PlayAsync();
        Do(player => { if (state == PlayerState.Paused) player.Pause(); else player.Stop(); }, state);
        Listen(4800);

        await PlayFileAsync(1);

        Assert.Equal(RampFrames, ListenToSilence().Length);
        ListenUntil(() => _last.File == 1, "the new file plays");
    }

    [Theory]
    [InlineData(AudioError.CorruptFile)]
    [InlineData(AudioError.OutputFailed)]
    public async Task An_error_stops_without_a_fade(AudioError error)
    {
        await PlayAsync();

        // An output that fails is opened once more.
        _breaking.BreakUntil(error, () => _player.Current.State == PlayerState.Stopped);

        Assert.Equal(error, _player.Current.LastError?.Error);
        Assert.Empty(Listen(480));
    }

    [Fact]
    public async Task A_file_that_cannot_open_lets_the_one_that_plays_fade_out()
    {
        await PlayAsync();

        var opened = await _player.OpenAsync(Path.Combine(Path.GetTempPath(), "missing.wav"));

        Assert.Equal((PlayerState.Stopped, AudioError.UnreadableFile), (opened.State, opened.LastError?.Error));
        AssertFallsAsTheCurve(ListenToSilence());
        Assert.Empty(Listen(480));
        await PlayFileAsync(1);
        ListenUntil(() => _last.File == 1, "a file that can open plays");
    }

    [Fact]
    public async Task Several_files_that_cannot_open_do_not_cut_the_fade_short()
    {
        await PlayAsync();

        await _player.OpenAsync(Path.Combine(Path.GetTempPath(), "missing.wav"));
        Listen(4800);
        await _player.OpenAsync(Path.Combine(Path.GetTempPath(), "missing too.wav"));
        await PlayFileAsync(1);

        ListenToSilence();
        AssertFallsAsTheCurve([.. _heard.Skip(Rate)]);
        Assert.Equal(Rate / 2, _heard.Count - Rate);
        ListenUntil(() => _last.File == 1, "the file that can open plays");
        Assert.Equal(new Heard(1, 0, 1), _heard[Rate * 3 / 2]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_file_that_breaks_while_it_fades_out_for_another_still_fades_to_the_end(bool paused)
    {
        await PlayAsync();
        await PlayFileAsync(1);
        if (paused) Do(player => player.Pause(), PlayerState.Paused);
        Listen(480);

        _breaking.Break(AudioError.CorruptFile);

        ListenToSilence();
        AssertFallsAsTheCurve([.. _heard.Skip(Rate)]);
        Assert.Equal(Rate / 2, _heard.Count - Rate);
        AssertStartsInFull(paused);
    }

    /// <summary>The second file has taken over; it is heard from its first frame, in full, once it plays.</summary>
    private void AssertStartsInFull(bool paused)
    {
        if (paused)
        {
            WaitUntil(() => _engine.Position == TimeSpan.Zero, "the new file is in its place");
            Assert.Empty(Listen(480));
            Assert.Equal((PlayerState.Paused, TimeSpan.Zero), (_player.Current.State, _player.Current.Position));
            Do(player => player.Play(), PlayerState.Playing);
        }

        ListenUntil(() => _last.File == 1, "the new file plays");
        Assert.Equal(new Heard(1, 0, 1), _heard.First(heard => heard.File == 1));
        Assert.Equal((PlayerState.Playing, null, false), (_player.Current.State, _player.Current.LastError, _player.Current.HasEnded));
    }

    [Fact]
    public async Task The_new_file_plays_when_the_device_is_lost_while_the_old_one_fades_out()
    {
        await PlayAsync();
        await PlayFileAsync(1);
        Listen(480);

        _breaking.Break(AudioError.DeviceLost);

        WaitUntil(() => _engine.Position == TimeSpan.Zero, "the new file is in its place");
        _last = Heard.Nothing; // the device is gone, and the sound with it
        AssertStartsInFull(paused: false);
    }

    [Fact]
    public async Task An_error_during_the_fade_of_a_stop_changes_nothing()
    {
        await PlayAsync();
        Do(player => player.Stop(), PlayerState.Stopped);

        _breaking.Break(AudioError.DeviceLost);
        Do(player => player.Play(), PlayerState.Playing); // queued after it

        Assert.Null(_player.Current.LastError);
        _last = Heard.Nothing; // the failure ended it at once
        Assert.Equal(new Heard(0, 0, 1), Listen(480)[0]);
    }

    // ------------------------------------------------------------------ the end of the file

    [Fact]
    public async Task A_file_that_ends_while_a_pause_fades_out_stays_paused_and_play_then_goes_on_past_its_end()
    {
        await _player.OpenAsync(_files.Brief);
        Listen(4800);
        Do(player => player.Pause(), PlayerState.Paused);

        ListenUntil(() => _player.Current.Position == TimeSpan.FromSeconds(0.3), "it is at its end");

        Assert.Equal((PlayerState.Paused, false), (_player.Current.State, _player.Current.HasEnded));
        Do(player => player.Play(), PlayerState.Stopped);
        Assert.True(_player.Current.HasEnded);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_file_that_ends_while_it_fades_out_makes_way_for_the_new_one(bool paused)
    {
        for (var round = 0; round < 10; round++)
        {
            _heard.Clear();
            await PlayBriefAsync(4800);
            await PlayFileAsync(1);
            if (paused) Do(player => player.Pause(), PlayerState.Paused);
            bool IsInItsPlace() => paused ? _engine.Position == TimeSpan.Zero : _engine.Position > TimeSpan.FromSeconds(0.5);
            using (StartDevice(IsInItsPlace)) WaitUntil(IsInItsPlace, "the new file is in its place");

            AssertStartsInFull(paused);
            Do(player => player.Stop(), PlayerState.Stopped);
            ListenToSilence();
        }
    }

    [Fact]
    public async Task A_file_that_ends_during_the_cut_of_a_seek_does_not_let_the_new_place_through_while_paused()
    {
        for (var round = 0; round < 10; round++)
        {
            await PlayBriefAsync(Files.BriefFrames - 96);
            Do(player => player.Pause(), PlayerState.Paused);
            var from = _heard.Count;
            using (StartDevice())
            {
                _player.Seek(TimeSpan.FromSeconds(0.1));
                var there = TimeSpan.FromSeconds(0.1);
                WaitUntil(() => _engine.Position == there && _player.Current.Position == there, "it is at the position"); // when the sound was over before the seek, the engine is there first
            }

            Assert.All(_heard.Skip(from), heard => Assert.InRange(heard.Frame, Files.BriefFrames - 96, Files.BriefFrames - 1));
            Assert.Equal((PlayerState.Paused, TimeSpan.FromSeconds(0.1)), (_player.Current.State, _player.Current.Position));
            from = _heard.Count;
            Do(player => player.Play(), PlayerState.Playing);
            ListenUntil(() => _heard.Count > from, "it plays");
            Assert.Equal(4800, _heard[from].Frame);
            Do(player => player.Stop(), PlayerState.Stopped);
            ListenToSilence();
        }
    }

    [Fact]
    public async Task Play_after_a_pause_that_reached_the_end_goes_on_past_it_before_the_fade_is_over()
    {
        await PlayBriefAsync(4800);
        Do(player => player.Pause(), PlayerState.Paused);
        ListenUntil(() => _last.Frame == _endsAt, "it is at its end");
        WaitUntil(() => _engine.HasEnded, "the engine has noticed");

        Do(player => player.Play(), PlayerState.Stopped);

        Assert.True(_player.Current.HasEnded);
    }

    // ------------------------------------------------------------------ a seek while it plays

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_seek_while_playing_is_a_cut_of_5_ms_and_a_rise_of_5_ms(bool smooth)
    {
        _player.SetSmoothFades(smooth);
        await PlayAsync();

        _player.Seek(TimeSpan.FromSeconds(7));

        WaitUntil(() => _player.Current.Position == TimeSpan.FromSeconds(7), "it is at the position"); // at once, though the old place is still heard
        Assert.Equal(PlayerState.Playing, _player.Current.State);
        var cut = ListenToSilence();
        Assert.Equal(RampFrames, cut.Length);
        Assert.Equal(FrameAt(TimeSpan.FromSeconds(1)), cut[0].Frame);
        var from = _heard.Count;
        ListenUntil(() => _heard.Count >= from + 4800, "it plays on");
        Assert.Equal(FrameAt(TimeSpan.FromSeconds(7)), _heard[from].Frame);
        Assert.Equal(RampFrames, _heard.Skip(from).TakeWhile(heard => heard.Gain < 1).Count() + 1);
        Assert.Equal(PlayerState.Playing, _player.Current.State);
    }

    [Fact]
    public async Task A_seek_to_the_start_begins_in_full()
    {
        await PlayAsync();
        WaitUntil(() => _player.Current.Position == TimeSpan.FromSeconds(1), "the time has been noticed");

        _player.Seek(TimeSpan.Zero);
        WaitUntil(() => _player.Current.Position == TimeSpan.Zero, "it has been asked for");

        Assert.Equal(RampFrames, ListenToSilence().Length);
        ListenUntil(() => _heard.Count > Rate + RampFrames, "it plays on");
        Assert.Equal(new Heard(0, 0, 1), _heard[Rate + RampFrames]);
    }

    [Fact]
    public async Task Seeks_while_a_slider_is_dragged_cost_one_cut_and_the_last_one_is_heard()
    {
        await PlayAsync();

        for (var second = 2; second <= 9; second++) _player.Seek(TimeSpan.FromSeconds(second));
        WaitUntil(() => _player.Current.Position == TimeSpan.FromSeconds(9), "it is at the last position");

        ListenToSilence();
        ListenUntil(() => _last.Gain == 1, "it plays on");
        Assert.Equal(FrameAt(TimeSpan.FromSeconds(9)), _heard[Rate + RampFrames].Frame);
    }

    // ------------------------------------------------------------------ an output that stops taking frames

    /// <summary>Longer than any fade may take.</summary>
    private void LetTheFadeTakeTooLong()
    {
        _time.Advance(TimeSpan.FromSeconds(10));
        _last = Heard.Nothing; // what was fading is given up
    }

    [Fact]
    public async Task A_stop_that_never_goes_silent_closes_the_output()
    {
        await PlayAsync();
        Do(player => player.Stop(), PlayerState.Stopped);

        LetTheFadeTakeTooLong();

        WaitUntil(() => _capture.Format == default, "the output is closed");
        Do(player => player.Play(), PlayerState.Playing);
        Assert.Equal(new Heard(0, 0, 1), Listen(480)[0]);
    }

    [Fact]
    public async Task A_file_waits_only_so_long_for_the_one_before_to_go_silent()
    {
        await PlayAsync();
        await PlayFileAsync(1);

        LetTheFadeTakeTooLong();

        WaitUntil(() => _engine.Position == TimeSpan.Zero, "the new file is in its place");
        AssertStartsInFull(paused: false);
    }

    [Theory]
    [InlineData(PlayerState.Playing)]
    [InlineData(PlayerState.Paused)]
    public async Task A_seek_waits_only_so_long_for_silence(PlayerState state)
    {
        await PlayAsync();
        if (state == PlayerState.Paused) Do(player => player.Pause(), state);
        _player.Seek(TimeSpan.FromSeconds(7));
        WaitUntil(() => _player.Current.Position == TimeSpan.FromSeconds(7), "it has been asked for");

        LetTheFadeTakeTooLong();

        // The output is given up: what plays goes on there on another; what is paused opens one when it resumes.
        WaitUntil(() => state == PlayerState.Playing ? _engine.Position == TimeSpan.FromSeconds(7) : _capture.Format == default, "the fade is given up");
        Assert.Equal((state, TimeSpan.FromSeconds(7)), (_player.Current.State, _player.Current.Position));
        Do(player => player.Play(), PlayerState.Playing);
        var from = _heard.Count;
        ListenUntil(() => _last.Gain == 1, "it plays");
        Assert.Equal(FrameAt(TimeSpan.FromSeconds(7)), _heard[from].Frame);
    }

    [Fact]
    public async Task A_pause_that_never_goes_silent_resumes_where_it_was()
    {
        await PlayAsync();
        Do(player => player.Pause(), PlayerState.Paused);

        LetTheFadeTakeTooLong();

        Do(player => player.Play(), PlayerState.Playing);
        ListenUntil(() => _last.Gain == 1, "it plays");
        Assert.Equal(FrameAt(TimeSpan.FromSeconds(1)), _heard[Rate].Frame);
    }

    // ------------------------------------------------------------------ closing

    [Fact]
    public async Task Closing_the_player_while_a_file_plays_is_a_cut_of_5_ms()
    {
        await PlayAsync();
        var closing = await BeginClosingAsync();

        // However late the device is by a real clock, the player waits for the cut.
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.NotEqual(default, _capture.Format);
        ListenToSilence();
        await closing;

        Assert.Equal(0, _last.Gain);
        Assert.InRange(_heard.Count - Rate, RampFrames - 1, RampFrames);
        Assert.Equal(default, _capture.Format);
    }

    [Fact]
    public async Task A_device_that_takes_no_sound_holds_up_closing_for_50_ms_only()
    {
        await PlayAsync();
        var closing = await BeginClosingAsync();

        _time.Advance(TimeSpan.FromMilliseconds(49));
        await Task.Delay(150, TestContext.Current.CancellationToken);
        Assert.NotEqual(default, _capture.Format);
        _time.Advance(TimeSpan.FromMilliseconds(1));

        await closing;
        Assert.Equal(default, _capture.Format);
        Assert.Equal(Rate, _heard.Count);
    }

    /// <summary>Disposes the player on another thread, and returns that once the cut was asked for, with enough in the deck to hear all of it.</summary>
    private async Task<Task> BeginClosingAsync()
    {
        WaitUntil(() => _output.HasFrames(4 * RampFrames), "there is enough to fall silent with");
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _breaking.FadingOut = asked.SetResult;
        var closing = Task.Run(_player.Dispose, TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        return closing;
    }
}
