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

    /// <summary>The output goes on for long enough that a loss before this is over.</summary>
    private async Task PlayOnAsync()
    {
        for (var i = 0; i < 3; i++)
        {
            _time.Advance(TimeSpan.FromMilliseconds(500)); // each is short enough not to be a sleep of the computer
            await SettleAsync();
        }
    }

    /// <summary>The system has another default device, and the player has heard of that.</summary>
    private async Task ChangeDefaultAndSettleAsync(CaptureDevice device)
    {
        var isTold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged(object? sender, EventArgs e) => isTold.TrySetResult(); // after the player's own handler
        _engine.DefaultDeviceChanged += OnChanged;
        _capture.SimulateDefaultDevice(device);
        await isTold.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        _engine.DefaultDeviceChanged -= OnChanged;
        await SettleAsync();
    }

    [Fact]
    public async Task The_chosen_device_pauses_where_it_was_heard_last_and_stays_paused_when_it_returns()
    {
        await PlayOnHeadphonesAsync();
        Unplug(_headphones);
        WaitForPause("Headphones");
        AssertPosition(1); // not what was decoded ahead

        _capture.Devices = [_speakers, _headphones];
        await ChangeDefaultAndSettleAsync(_headphones);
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
    public async Task Play_in_the_fade_of_a_pause_stays_paused_when_the_device_does_not_start_or_open_again()
    {
        await PlayOnHeadphonesAsync();
        Do(player => player.Pause(), PlayerState.Paused);
        await SettleAsync();
        _breaking.FailsToPlayOnce = true;
        _capture.Devices = [_speakers, _headphones with { IsTaken = true }];

        _player.Play();

        WaitForPause("Headphones");
        Assert.True(_player.Current.OutputLoss!.IsThere);
        AssertPosition(1);
    }

    /// <summary>What was asked for after the pause is still to come when Play is, and nothing of it has been heard.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task So_it_does_at_the_place_or_file_asked_for_after_the_pause(bool isOtherFile, bool isReported)
    {
        await PlayOnHeadphonesAsync();
        Do(player => player.Pause(), PlayerState.Paused);
        if (isOtherFile) await _player.OpenAsync(_files.Paths[1]);
        else _player.Seek(TimeSpan.FromSeconds(12));
        _player.Play();
        await SettleAsync();
        Assert.Equal(PlayerState.Playing, _player.Current.State); // it is to play
        _breaking.FailsToPlayOnce = true;
        _capture.Devices = [_speakers, _headphones with { IsTaken = true }];

        if (isReported) _breaking.Break(AudioError.OutputFailed);
        else ListenToSilence();

        WaitForPause("Headphones");
        Assert.True(_player.Current.OutputLoss!.IsThere);
        AssertPosition(isOtherFile ? 0 : 12);
        Assert.Equal(_files.Paths[isOtherFile ? 1 : 0], _player.Current.Path);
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_loss_while_play_fades_in_keeps_the_place(bool isChosen)
    {
        _player.SetSmoothFades(true);
        if (isChosen) await PlayOnHeadphonesAsync();
        else await PlayAsync();
        Do(player => player.Pause(), PlayerState.Paused);
        ListenUntil(() => _capture.IsFadedOut, "it is silent");
        await SettleAsync();
        Do(player => player.Play(), PlayerState.Playing);
        Listen(Rate / 10);
        Assert.InRange(_last.Gain, 0.01, 0.9); // in the middle of the fade
        var place = _heard.Count(heard => heard.Gain > 0) + 1; // one frame at the bottom of the fade is silent

        if (isChosen)
        {
            Unplug(_headphones);
            WaitForPause("Headphones");
            Assert.Equal(place, _player.Current.Position.TotalSeconds * Rate, 2.0);
            Do(player => player.Play(), PlayerState.Playing);
        }
        else
        {
            Unplug(_speakers, nextDefault: _headphones);
            WaitUntil(() => _capture.OpenDevice == _headphones, "it has moved");
            Assert.Equal(PlayerState.Playing, _player.Current.State);
        }

        var from = _heard.Count;
        ListenUntil(() => _heard.Count > from && _last.Gain == 1, "it plays in full");
        var first = _heard.Skip(from).First(heard => heard.Gain > 0);
        Assert.InRange(first.Frame, (place - 3) % Files.Period, (place + 3) % Files.Period);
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

    [Fact]
    public async Task A_chosen_device_that_has_gone_pauses_also_when_only_an_error_says_so()
    {
        await PlayOnHeadphonesAsync();
        _capture.Devices = [_speakers];

        _capture.SimulateError("It takes no more.");

        WaitForPause("Headphones");
        AssertPosition(1);
    }

    /// <summary>PulseAudio suspends an idle device, which looks like a loss; the system can also still list one that has gone.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_loss_of_a_chosen_device_that_is_still_listed_goes_on_there_if_it_opens(bool opens)
    {
        await PlayOnHeadphonesAsync();
        var moves = _breaking.Moves;
        if (!opens) _capture.Devices = [_speakers, _headphones with { FailsToOpen = true }];

        _capture.SimulateDeviceLost("It stopped.");
        _last = Heard.Nothing;

        if (!opens)
        {
            WaitForPause("Headphones");
            AssertPosition(1);
            return;
        }

        WaitUntil(() => _breaking.Moves == moves + 1, "it is opened again");
        ListenUntil(() => _heard.Count >= 3 * Rate / 2, "it plays on");
        for (var i = Rate; i < _heard.Count; i++) Assert.Equal(i % Files.Period, _heard[i].Frame);
        Assert.Equal((PlayerState.Playing, null, null), (_player.Current.State, _player.Current.OutputLoss, _player.Current.MissingDevice));
        await SettleAsync();
        _capture.SimulateDeviceLost("It stopped again."); // at once: then it has gone, whatever the list says
        WaitForPause("Headphones");
    }

    [Fact]
    public async Task A_chosen_device_that_goes_just_as_it_is_opened_again_does_not_play_on_another()
    {
        await PlayOnHeadphonesAsync();
        _breaking.Reopening = () => _capture.Devices = [_speakers];

        _capture.SimulateDeviceLost("It stopped.");

        WaitForPause("Headphones");
        Assert.InRange(_player.Current.Position.TotalSeconds, 0.9999, 1.01);
        Assert.Null(_player.Current.MissingDevice);
    }

    [Fact]
    public async Task A_loss_while_paused_at_the_end_of_the_file_keeps_that_place()
    {
        MoveTo(_headphones);
        await PlayBriefAsync(Files.BriefFrames - 480);
        Do(player => player.Pause(), PlayerState.Paused); // the file ends within its fade
        WaitUntil(() => Listen(480).Length == 0 && _engine is { HasEnded: true, IsFadedOut: true } && _player.Current.Position == _engine.Position, "it has ended, and is silent");
        await SettleAsync();

        await UnplugAndSettleAsync(_headphones);

        Assert.Equal((PlayerState.Paused, false, null), (_player.Current.State, _player.Current.HasEnded, _player.Current.OutputLoss));
        AssertPosition(Files.BriefFrames / (double)Rate);
        _player.Play();
        ListenUntil(() => _player.Current.HasEnded, "it ends when it goes on");
    }

    // ------------------------------------------------------------------ another failure

    /// <summary>As when the user changes the format of the device in Windows while it plays.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_device_that_fails_but_is_still_there_is_opened_once_more_and_goes_on(bool isChosen)
    {
        if (isChosen) MoveTo(_headphones);
        await PlayAsync();
        var moves = _breaking.Moves;

        for (var i = 1; i <= 3; i++)
        {
            _capture.SimulateError("Its format has changed.");
            _last = Heard.Nothing;
            WaitUntil(() => _breaking.Moves == moves + i, "it is opened again");
            var until = _heard.Count + (Rate / 2);
            ListenUntil(() => _heard.Count >= until, "it plays on");
            await PlayOnAsync(); // so the next is another failure
        }

        for (var i = Rate; i < _heard.Count; i++) Assert.Equal(i % Files.Period, _heard[i].Frame);
        Assert.Equal((PlayerState.Playing, null, null), (_player.Current.State, _player.Current.LastError, _player.Current.OutputLoss));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task One_that_then_fails_again_stops_with_its_error(bool isChosen)
    {
        if (isChosen) MoveTo(_headphones);
        await PlayAsync();
        var moves = _breaking.Moves;
        _capture.SimulateError("It takes no more.");
        WaitUntil(() => _breaking.Moves == moves + 1, "it is opened again");
        _last = Heard.Nothing;
        Listen(1440); // what fills its buffer
        await SettleAsync();

        _capture.SimulateError("Not now either.");

        WaitUntil(() => _player.Current.State == PlayerState.Stopped, "it stops");
        Assert.Equal((AudioError.OutputFailed, "Not now either.", null), (_player.Current.LastError!.Error, _player.Current.LastError.Message, _player.Current.OutputLoss));
        Assert.Equal(moves + 1, _breaking.Moves);
    }

    [Fact]
    public async Task Another_default_device_starts_without_the_failures_of_the_one_before()
    {
        await PlayAsync();
        _capture.SimulateError("It takes no more.");
        WaitUntil(() => _breaking.Moves == 1, "it is opened again");
        _last = Heard.Nothing;
        ListenThroughMove(() => _capture.SimulateDefaultDevice(_headphones));
        await SettleAsync();

        _capture.SimulateError("Its first one.");

        WaitUntil(() => _breaking.Moves == 3 || _player.Current.State == PlayerState.Stopped, "it has dealt with that");
        _last = Heard.Nothing;
        ListenUntil(() => _last.Gain == 1, "it plays on");
        Assert.Equal((_headphones, PlayerState.Playing, null), (_capture.OpenDevice, _player.Current.State, _player.Current.LastError));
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
        await ChangeDefaultAndSettleAsync(_headphones); // the system says it only now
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
        await ChangeDefaultAndSettleAsync(_headphones);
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Another_file_asked_for_while_it_waits_waits_in_its_place(bool comes)
    {
        await PlayAsync();
        await UnplugAndSettleAsync(_speakers);
        _time.Advance(LongEnough / 2);

        var opened = await _player.OpenAsync(_files.Paths[1]);
        Assert.Equal((PlayerState.Playing, _files.Paths[1], TimeSpan.Zero, null), (opened.State, opened.Path, opened.Position, opened.LastError));

        if (!comes)
        {
            _time.Advance(LongEnough / 2); // the wait doesn't begin again
            WaitForPause(null);
            Assert.Equal((_files.Paths[1], TimeSpan.Zero), (_player.Current.Path, _player.Current.Position));
        }

        _capture.Devices = [_headphones];
        if (comes) _time.Advance(TimeSpan.FromMilliseconds(200));
        else Do(player => player.Play(), PlayerState.Playing);
        ListenUntil(() => _last.File == 1, "it plays");
        Assert.Equal(new Heard(1, 0, 1), _heard.First(heard => heard.File == 1));
        Assert.Equal((PlayerState.Playing, TimeSpan.FromSeconds(30)), (_player.Current.State, _player.Current.Duration));
    }

    [Fact]
    public async Task A_file_that_cannot_open_while_it_waits_is_an_error()
    {
        await PlayAsync();
        await UnplugAndSettleAsync(_speakers);

        var opened = await _player.OpenAsync(_files.Brief + ".gone");

        Assert.Equal((PlayerState.Stopped, AudioError.UnreadableFile), (opened.State, opened.LastError?.Error));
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
        await PlayOnAsync();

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

    /// <summary>A device that is started takes what fills its buffer, also when it then stands still.</summary>
    private void FillItsBuffer()
    {
        _last = Heard.Nothing;
        _capture.SimulatedTicks++;
        Assert.Equal(BufferFrames, Listen(BufferFrames).Length);
        SettleAsync().GetAwaiter().GetResult();
    }

    private const int BufferFrames = Rate * 30 / 1000;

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
        FillItsBuffer();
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
        FillItsBuffer();
        LetItStall();

        WaitForPause(null);
        AssertPosition(1 + (BufferFrames / (double)Rate));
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
