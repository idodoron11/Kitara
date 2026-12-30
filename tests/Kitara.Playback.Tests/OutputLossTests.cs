using Kitara.Audio;

namespace Kitara.Playback.Tests;

/// <summary>The device that plays is lost: the chosen one pauses playback, and the default one gives way to the next.</summary>
public sealed class OutputLossTests(FadeTestBase.Files files) : FadeTestBase(files)
{
    private static readonly TimeSpan LongEnough = TimeSpan.FromSeconds(2); // to wait for another default device

    private async Task PlayOnHeadphonesAsync(double seconds = 1)
    {
        MoveTo(_headphones);
        await PlayAsync(seconds);
    }

    /// <summary>The sound goes with the device, at whatever level it was.</summary>
    private void Unplug(CaptureDevice device, CaptureDevice? nextDefault = null)
    {
        _capture.SimulateUnplugged(device, nextDefault);
        _last = Heard.Nothing;
    }

    /// <summary>Until the player has dealt with it, too.</summary>
    private Task UnplugAndSettleAsync(CaptureDevice device)
    {
        Unplug(device);
        WaitUntil(() => _capture.Format == default, "it is closed");
        return SettleAsync();
    }

    private void WaitForPause(string? device)
    {
        WaitUntil(() => _player.Current is { State: PlayerState.Paused, OutputLoss: not null }, "it is paused");
        Assert.Equal((device, null), (_player.Current.OutputLoss!.Device, _player.Current.LastError));
        Assert.Equal(default, _capture.Format); // closed
    }

    /// <summary>What was heard since is the first file from <paramref name="frame"/> on, which a position gives to within one frame.</summary>
    private void AssertPlaysFrom(int frame)
    {
        var from = _heard.Count;
        ListenUntil(() => _heard.Count > from && _last.Gain == 1, "it plays in full");
        var first = _heard.Skip(from).First(heard => heard.Gain > 0);
        Assert.Equal(0, first.File);
        Assert.InRange(first.Frame, (frame - 1) % Files.Period, (frame + 1) % Files.Period);
    }

    private void AssertPosition(double seconds) => Assert.Equal(seconds, _player.Current.Position.TotalSeconds, 1.0 / Rate);

    /// <summary>All commands given before have run.</summary>
    private Task SettleAsync() => _player.HoldNextAsync();

    // ------------------------------------------------------------------ the chosen device

    [Fact]
    public async Task The_chosen_device_pauses_where_it_was_heard_last_and_stays_paused_when_it_returns()
    {
        await PlayOnHeadphonesAsync();
        Unplug(_headphones);
        WaitForPause("Headphones");
        AssertPosition(1); // not what was decoded ahead

        _capture.Devices = [_speakers, _headphones];
        _capture.SimulateDefaultDevice(_headphones);
        _time.Advance(TimeSpan.FromMinutes(1));
        await SettleAsync();
        Assert.Equal((PlayerState.Paused, default), (_player.Current.State, _capture.Format));
        Assert.NotNull(_player.Current.OutputLoss);

        Do(player => player.Play(), PlayerState.Playing);
        Assert.Equal((_headphones, null, null), (_capture.OpenDevice, _player.Current.OutputLoss, _player.Current.MissingDevice));
        AssertPlaysFrom(Rate);
    }

    [Fact]
    public async Task Play_goes_on_with_the_default_device_while_the_chosen_one_is_missing()
    {
        await PlayOnHeadphonesAsync();
        Unplug(_headphones);
        WaitForPause("Headphones");

        Do(player => player.Play(), PlayerState.Playing);

        Assert.Equal((_speakers, null, "Headphones"), (_capture.OpenDevice, _player.Current.OutputLoss, _player.Current.MissingDevice));
        AssertPlaysFrom(Rate);
    }

    [Fact]
    public async Task Play_with_no_device_at_all_stays_paused_and_says_so_each_time()
    {
        await PlayOnHeadphonesAsync();
        _capture.SimulateUnplugged(_speakers);
        Unplug(_headphones);
        WaitForPause("Headphones");

        for (var i = 0; i < 2; i++)
        {
            var before = _player.Current.OutputLoss;
            _player.Play();
            WaitUntil(() => !ReferenceEquals(_player.Current.OutputLoss, before), "it says why");
            WaitForPause(null);
            AssertPosition(1);
        }

        _capture.Devices = [_speakers];
        Do(player => player.Play(), PlayerState.Playing);
        AssertPlaysFrom(Rate);
    }

    [Fact]
    public async Task A_loss_while_paused_keeps_the_place_and_says_nothing()
    {
        await PlayOnHeadphonesAsync();
        Do(player => player.Pause(), PlayerState.Paused);
        ListenToSilence();
        WaitUntil(() => _player.Current.Position == _engine.Position, "the pause is over");
        var at = _player.Current.Position;

        await UnplugAndSettleAsync(_headphones);

        Assert.Equal((PlayerState.Paused, at, null, null), (_player.Current.State, _player.Current.Position, _player.Current.OutputLoss, _player.Current.LastError));
        Do(player => player.Play(), PlayerState.Playing);
        Assert.Equal("Headphones", _player.Current.MissingDevice);
        AssertPlaysFrom((int)Math.Round(at.TotalSeconds * Rate));
    }

    [Fact]
    public async Task A_loss_nobody_told_of_while_paused_is_found_out_when_it_resumes()
    {
        await PlayOnHeadphonesAsync();
        Do(player => player.Pause(), PlayerState.Paused);
        ListenToSilence();
        WaitUntil(() => _player.Current.Position == _engine.Position, "the pause is over");
        var at = _player.Current.Position;
        _breaking.FailsToPlayOnce = true;
        _capture.Devices = [_speakers];

        Do(player => player.Play(), PlayerState.Playing);

        Assert.Equal((_speakers, "Headphones"), (_capture.OpenDevice, _player.Current.MissingDevice));
        AssertPlaysFrom((int)Math.Round(at.TotalSeconds * Rate));
    }

    [Fact]
    public async Task A_loss_while_stopped_changes_nothing()
    {
        await PlayOnHeadphonesAsync();
        Do(player => player.Stop(), PlayerState.Stopped);
        Listen(48);

        await UnplugAndSettleAsync(_headphones); // while it still fades out

        Assert.Equal((PlayerState.Stopped, null, null, false), (_player.Current.State, _player.Current.OutputLoss, _player.Current.LastError, _player.Current.HasEnded));
        Do(player => player.Play(), PlayerState.Playing);
        AssertPlaysFrom(0);
    }

    [Fact]
    public async Task A_loss_while_a_pause_fades_out_leaves_it_paused_there()
    {
        await PlayOnHeadphonesAsync();
        Do(player => player.Pause(), PlayerState.Paused);
        Listen(480);

        await UnplugAndSettleAsync(_headphones);

        Assert.Equal((PlayerState.Paused, null), (_player.Current.State, _player.Current.OutputLoss));
        AssertPosition(_heard.Count / (double)Rate);
    }

    [Fact]
    public async Task A_loss_while_a_seek_waits_for_silence_pauses_at_the_place_asked_for()
    {
        await PlayOnHeadphonesAsync();
        _player.Seek(TimeSpan.FromSeconds(5));
        await SettleAsync();
        Listen(48);

        Unplug(_headphones);

        WaitForPause("Headphones");
        AssertPosition(5);
        Do(player => player.Play(), PlayerState.Playing);
        AssertPlaysFrom(5 * Rate);
    }

    [Fact]
    public async Task A_loss_during_a_skip_pauses_at_the_start_of_the_new_file()
    {
        await PlayOnHeadphonesAsync();
        await PlayFileAsync(1);
        Listen(48); // the old one is still heard

        Unplug(_headphones);

        WaitForPause("Headphones");
        Assert.Equal((_files.Paths[1], TimeSpan.Zero), (_player.Current.Path, _player.Current.Position));
        Do(player => player.Play(), PlayerState.Playing);
        ListenUntil(() => _last.File == 1, "it plays");
        Assert.Equal(new Heard(1, 0, 1), _heard.First(heard => heard.File == 1));
    }

    [Theory]
    [InlineData(-480)] // well before the join
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(480)]
    public async Task A_loss_around_a_join_keeps_the_track_that_was_heard_and_what_follows(int frames)
    {
        MoveTo(_headphones);
        await _player.OpenAsync(_files.Brief);
        _endsAt = Files.BriefFrames - 1;
        Assert.Null(await _player.PrepareNextAsync(_files.Paths[1]));
        ListenUntil(() => _heard.Count >= Files.BriefFrames + frames, "it is there", step: 1);

        Unplug(_headphones);

        WaitForPause("Headphones");
        var hasJoined = _player.Current.Path == _files.Paths[1];
        if (frames != 0) Assert.Equal(frames > 0, hasJoined); // at 0 both are right
        AssertPosition(hasJoined ? Math.Max(0, frames) / (double)Rate : (Files.BriefFrames + frames) / (double)Rate);

        var (from, lets) = (_heard.Count, _breaking.Lets);
        Do(player => player.Play(), PlayerState.Playing);
        if (!hasJoined) WaitUntil(() => _breaking.Lets > lets, "the next is ready again"); // as it is long before the last frames are heard
        ListenUntil(() => _last is { File: 1, Gain: 1 }, "the second plays");
        Assert.True(_heard.Skip(from).First(heard => heard.File == 1).Frame <= Math.Max(0, frames)); // no part of it was skipped
        WaitUntil(() => _player.Current.Path == _files.Paths[1], "it is the open one");
        Assert.Equal((null, 1), (_player.Current.LastError, _player.Current.JoinCount));
    }

    [Fact]
    public async Task Commands_work_while_it_is_paused_without_a_device()
    {
        await PlayOnHeadphonesAsync();
        Unplug(_headphones);
        WaitForPause("Headphones");
        var loss = _player.Current.OutputLoss;

        _player.Seek(TimeSpan.FromSeconds(7));
        _player.Pause();
        var next = _player.PrepareNextAsync(_files.Paths[1]); // it is opened with the file
        await SettleAsync();
        AssertPosition(7);
        Assert.Same(loss, _player.Current.OutputLoss);
        Assert.False(next.IsCompleted);

        Do(player => player.Stop(), PlayerState.Stopped);
        Assert.Null(await next);
        Assert.Null(_player.Current.OutputLoss);
        await PlayFileAsync(2);
        ListenUntil(() => _last is { File: 2, Gain: 1 }, "another plays");
    }

    [Fact]
    public async Task Another_choice_takes_the_message_away_but_starts_nothing()
    {
        await PlayOnHeadphonesAsync();
        Unplug(_headphones);
        WaitForPause("Headphones");

        _player.SetOutputDevice(null);
        WaitUntil(() => _player.Current.OutputLoss is null, "the message is gone");

        Assert.Equal((PlayerState.Paused, default), (_player.Current.State, _capture.Format));
        Do(player => player.Play(), PlayerState.Playing);
        Assert.Equal((_speakers, null), (_capture.OpenDevice, _player.Current.MissingDevice));
        AssertPlaysFrom(Rate);
    }

    [Theory]
    [InlineData(AudioError.OutputFailed)]
    [InlineData(AudioError.NoOutputDevice)]
    public async Task Another_failure_of_the_output_stops_with_its_error(AudioError error)
    {
        await PlayOnHeadphonesAsync();
        _breaking.Break(error);
        WaitUntil(() => _player.Current.State == PlayerState.Stopped, "it stops");
        Assert.Equal((error, null), (_player.Current.LastError!.Error, _player.Current.OutputLoss));
    }

    // ------------------------------------------------------------------ the default device

    [Fact]
    public async Task The_next_default_device_goes_on_with_the_next_frame()
    {
        using var recorder = new SnapshotRecorder(_player);
        await PlayAsync();

        Unplug(_speakers, nextDefault: _headphones);

        WaitUntil(() => _breaking.Moves == 1, "it has moved");
        ListenUntil(() => _heard.Count >= 2 * Rate, "it plays on");
        Assert.Equal(_headphones, _capture.OpenDevice);
        for (var i = Rate; i < _heard.Count; i++) Assert.Equal(i % Files.Period, _heard[i].Frame);
        _capture.SimulateDefaultDevice(_headphones); // the system says it only now
        await SettleAsync();
        Assert.Equal(1, _breaking.Moves);
        Assert.All(recorder.Seen, seen => Assert.Equal((PlayerState.Playing, null), (seen.Snapshot.State, seen.Snapshot.OutputLoss)));
    }

    [Fact]
    public async Task So_it_does_when_the_change_is_told_before_the_loss()
    {
        await PlayAsync();
        ListenThroughMove(() => _capture.SimulateDefaultDevice(_headphones));
        _capture.SimulateUnplugged(_speakers); // nothing is open on it any more
        await SettleAsync();

        ListenUntil(() => _heard.Count >= 2 * Rate, "it plays on");
        Assert.Equal((_headphones, 1, PlayerState.Playing), (_capture.OpenDevice, _breaking.Moves, _player.Current.State));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task It_waits_for_a_default_device_that_comes_later(bool isTold)
    {
        using var recorder = new SnapshotRecorder(_player);
        await PlayAsync();
        await UnplugAndSettleAsync(_speakers);
        _time.Advance(LongEnough / 2);
        await SettleAsync();
        Assert.Equal(PlayerState.Playing, _player.Current.State);

        _capture.Devices = [_headphones];
        if (isTold) _capture.SimulateDefaultDevice(_headphones);
        else _time.Advance(TimeSpan.FromMilliseconds(200)); // it looks by itself

        WaitUntil(() => _capture.OpenDevice == _headphones && _capture.Format != default, "it plays there");
        AssertPlaysFrom(Rate);
        Assert.All(recorder.Seen, seen => Assert.Equal((PlayerState.Playing, null), (seen.Snapshot.State, seen.Snapshot.OutputLoss)));
    }

    [Fact]
    public async Task It_pauses_when_no_other_comes_and_stays_so()
    {
        await PlayAsync();
        await UnplugAndSettleAsync(_speakers);
        _time.Advance(LongEnough);
        WaitForPause(null);
        AssertPosition(1);

        _capture.Devices = [_headphones];
        _capture.SimulateDefaultDevice(_headphones);
        _time.Advance(TimeSpan.FromMinutes(1));
        await SettleAsync();
        Assert.Equal((PlayerState.Paused, default), (_player.Current.State, _capture.Format));

        Do(player => player.Play(), PlayerState.Playing);
        Assert.Null(_player.Current.OutputLoss);
        AssertPlaysFrom(Rate);
    }

    [Fact]
    public async Task A_default_device_that_is_back_at_once_goes_on()
    {
        await PlayAsync();
        await UnplugAndSettleAsync(_speakers);
        _capture.Devices = [_speakers];
        _capture.SimulateDefaultDevice(_speakers);

        AssertPlaysFrom(Rate);
        Assert.Equal((PlayerState.Playing, null), (_player.Current.State, _player.Current.OutputLoss));
    }

    [Fact]
    public async Task Commands_are_answered_while_it_waits()
    {
        await PlayAsync();
        await UnplugAndSettleAsync(_speakers);

        _player.Seek(TimeSpan.FromSeconds(5));
        Do(player => player.Pause(), PlayerState.Paused);
        AssertPosition(5);
        _time.Advance(LongEnough * 2);
        await SettleAsync();
        Assert.Null(_player.Current.OutputLoss); // the user paused it

        _capture.Devices = [_headphones];
        Do(player => player.Play(), PlayerState.Playing);
        AssertPlaysFrom(5 * Rate);

        await UnplugAndSettleAsync(_headphones);
        Do(player => player.Stop(), PlayerState.Stopped);
        _capture.Devices = [_speakers];
        _time.Advance(LongEnough * 2);
        await SettleAsync();
        Assert.Equal((PlayerState.Stopped, default), (_player.Current.State, _capture.Format));
    }

    [Fact]
    public async Task Another_device_chosen_while_it_waits_plays_at_once()
    {
        await PlayAsync();
        await UnplugAndSettleAsync(_speakers);
        _capture.Devices = [_headphones];

        _player.SetOutputDevice(_headphones.Device);

        AssertPlaysFrom(Rate);
        Assert.Equal((_headphones, null), (_capture.OpenDevice, _player.Current.MissingDevice));
    }

    [Fact]
    public async Task Two_losses_in_a_row_go_on_with_the_third_device()
    {
        var third = new CaptureDevice(new AudioDevice("3", "Third"), Rate);
        _capture.Devices = [_speakers, _headphones, third];
        await PlayAsync();
        Unplug(_speakers, nextDefault: _headphones);
        WaitUntil(() => _breaking.Moves == 1, "it has moved");

        Unplug(_headphones, nextDefault: third); // before a frame was heard there
        WaitUntil(() => _capture.Format == default || _capture.OpenDevice == third, "that is lost too");
        await SettleAsync();
        _time.Advance(TimeSpan.FromMilliseconds(200));

        WaitUntil(() => _capture.OpenDevice == third && _capture.Format != default, "it plays there");
        AssertPlaysFrom(Rate);
        Assert.Equal((PlayerState.Playing, null), (_player.Current.State, _player.Current.OutputLoss));
    }

    [Fact]
    public async Task A_loss_long_after_another_is_a_new_one()
    {
        await PlayAsync();
        Unplug(_speakers, nextDefault: _headphones);
        WaitUntil(() => _breaking.Moves == 1, "it has moved");
        ListenUntil(() => _last.Gain == 1, "it plays on");
        _capture.Devices = [_speakers, _headphones];
        await SettleAsync();
        _time.Advance(LongEnough * 10);

        Unplug(_headphones, nextDefault: _speakers);

        WaitUntil(() => _breaking.Moves == 2, "it has moved at once");
        ListenUntil(() => _heard.Count >= 2 * Rate, "it plays on");
        Assert.Equal((PlayerState.Playing, _speakers), (_player.Current.State, _capture.OpenDevice));
    }

    [Fact]
    public async Task The_default_device_in_place_of_a_missing_one_is_followed_too()
    {
        _player.SetOutputDevice(new AudioDevice("9", "Gone"));
        await PlayAsync();

        Unplug(_speakers, nextDefault: _headphones);
        WaitUntil(() => _capture.OpenDevice == _headphones, "it has moved");
        ListenUntil(() => _heard.Count >= 2 * Rate, "it plays on");

        Assert.Equal((PlayerState.Playing, "Gone", null), (_player.Current.State, _player.Current.MissingDevice, _player.Current.OutputLoss));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_device_that_goes_while_playback_moves_to_it_is_a_loss(bool isChosen)
    {
        CaptureDevice? going = null;
        going = new CaptureDevice(new AudioDevice("3", "Going"), Rate, FailsToOpen: true, Opening: () => _capture.Devices = [_speakers]);
        _capture.Devices = [_speakers, going];
        await PlayAsync();

        ListenThroughMove(() =>
        {
            if (isChosen) _player.SetOutputDevice(going.Device);
            else _capture.SimulateDefaultDevice(going);
        });

        if (isChosen)
        {
            WaitForPause("Going");
            Assert.InRange(_player.Current.Position.TotalSeconds, 1, 1.01);
            return;
        }

        _last = Heard.Nothing;
        _time.Advance(TimeSpan.FromMilliseconds(200));
        ListenUntil(() => _last.Gain == 1, "it plays on");
        Assert.Equal((PlayerState.Playing, null, _speakers), (_player.Current.State, _player.Current.OutputLoss, _capture.OpenDevice));
    }

    // ------------------------------------------------------------------ an output that stops without a word

    private void LetItStall()
    {
        for (var i = 0; i < 7; i++)
        {
            _time.Advance(TimeSpan.FromMilliseconds(500)); // each is short enough not to be a sleep of the computer
            SettleAsync().GetAwaiter().GetResult();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_output_that_asks_for_no_more_is_lost(bool isChosen)
    {
        if (isChosen) MoveTo(_headphones);
        _capture.SimulatedTicks = 1;
        await PlayAsync();
        await SettleAsync();
        _capture.Devices = isChosen ? [_speakers] : [_headphones];

        LetItStall();
        _last = Heard.Nothing;

        if (isChosen)
        {
            WaitForPause("Headphones");
            AssertPosition(1);
        }
        else
        {
            WaitUntil(() => _capture.OpenDevice == _headphones, "it goes on there");
            ListenUntil(() => _last.Gain == 1, "it plays");
            Assert.Equal(PlayerState.Playing, _player.Current.State);
        }
    }

    [Fact]
    public async Task A_chosen_device_that_is_there_but_takes_no_sound_is_opened_again_once_and_then_fails()
    {
        MoveTo(_headphones);
        _capture.SimulatedTicks = 1;
        await PlayAsync();
        await SettleAsync();
        var moves = _breaking.Moves;

        LetItStall();
        Assert.Equal((moves + 1, PlayerState.Playing), (_breaking.Moves, _player.Current.State));
        LetItStall();

        WaitUntil(() => _player.Current.State == PlayerState.Stopped, "it fails");
        Assert.Equal((AudioError.OutputFailed, null), (_player.Current.LastError!.Error, _player.Current.OutputLoss));
    }

    [Fact]
    public async Task A_default_device_that_never_takes_sound_pauses_in_the_end()
    {
        _capture.SimulatedTicks = 1;
        await PlayAsync();
        await SettleAsync();

        LetItStall();
        Assert.Equal((1, PlayerState.Playing), (_breaking.Moves, _player.Current.State));
        LetItStall();

        WaitForPause(null);
        AssertPosition(1);
    }

    [Fact]
    public async Task A_computer_that_slept_has_lost_nothing()
    {
        _capture.SimulatedTicks = 1;
        await PlayAsync();
        await SettleAsync();

        _time.Advance(TimeSpan.FromHours(8));
        await SettleAsync();
        await SettleAsync();

        Assert.Equal((0, PlayerState.Playing), (_breaking.Moves, _player.Current.State));
    }
}
