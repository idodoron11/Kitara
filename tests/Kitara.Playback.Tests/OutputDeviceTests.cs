using Kitara.Audio;

namespace Kitara.Playback.Tests;

/// <summary>Choosing the output device and following the system's default one, whatever the player is doing.</summary>
public sealed class OutputDeviceTests(FadeTestBase.Files files) : FadeTestBase(files)
{
    /// <summary>From the frame heard at <paramref name="from"/> on, all of the first file was heard in order, but for the silent ones where a cut ends.</summary>
    private void AssertNothingIsLostOrRepeated(int from = 0)
    {
        for (var i = from; i < _heard.Count; i++)
            if (_heard[i].Gain > 0)
                Assert.Equal((0, (_heard[from].Frame + i - from) % Files.Period), (_heard[i].File, _heard[i].Frame));
    }

    [Fact]
    public async Task Another_device_goes_on_with_the_next_frame()
    {
        await PlayAsync();
        MoveTo(_headphones);
        ListenUntil(() => _heard.Count >= 2 * Rate, "it plays on");

        Assert.Equal(_headphones, _capture.OpenDevice);
        Assert.Equal((PlayerState.Playing, 1f), (_player.Current.State, _last.Gain));
        AssertNothingIsLostOrRepeated();
        MoveTo(null);
        Assert.Equal(_speakers, _capture.OpenDevice);
        ListenUntil(() => _heard.Count >= 3 * Rate, "it plays on");
        AssertNothingIsLostOrRepeated();
    }

    [Fact]
    public async Task The_device_that_is_chosen_already_changes_nothing()
    {
        MoveTo(_headphones);
        await PlayAsync();
        _player.SetOutputDevice(_headphones.Device with { });
        await _player.HoldNextAsync(); // it has run

        Assert.Equal(1, _breaking.Moves);
    }

    [Fact]
    public async Task A_paused_track_stays_paused_and_resumes_on_the_other_device()
    {
        await PlayAsync();
        Do(player => player.Pause(), PlayerState.Paused);
        ListenToSilence();
        WaitUntil(() => _player.Current.Position == _engine.Position, "the pause is over");
        var at = _player.Current.Position;

        MoveTo(_headphones);

        Assert.Equal((PlayerState.Paused, at), (_player.Current.State, _player.Current.Position));
        Assert.Empty(Listen(480));
        Do(player => player.Play(), PlayerState.Playing);
        ListenUntil(() => _last.Gain == 1, "it plays in full again");
        AssertNothingIsLostOrRepeated();
    }

    [Fact]
    public async Task A_file_that_is_stopped_starts_on_the_device_chosen_meanwhile()
    {
        await PlayAsync(0.1);
        Do(player => player.Stop(), PlayerState.Stopped);
        MoveTo(_headphones); // while it still fades out
        ListenToSilence();
        MoveTo(_speakers);

        var before = _heard.Count;
        Do(player => player.Play(), PlayerState.Playing);
        ListenUntil(() => _heard.Count > before, "it plays");
        Assert.Equal(_speakers, _capture.OpenDevice);
        Assert.Equal(new Heard(0, 0, 1), _heard[before]);
    }

    [Fact]
    public async Task The_default_device_is_followed_while_it_plays_and_while_it_is_paused()
    {
        await PlayAsync();
        ListenThroughMove(() => _capture.SimulateDefaultDevice(_headphones));
        Assert.Equal(_headphones, _capture.OpenDevice);

        // The system says so once more: nothing moves, so nothing is heard of that.
        _capture.SimulateDefaultDevice(_headphones);
        ListenUntil(() => _heard.Count >= 2 * Rate, "it plays on");
        AssertNothingIsLostOrRepeated();

        Do(player => player.Pause(), PlayerState.Paused);
        ListenToSilence();
        ListenThroughMove(() => _capture.SimulateDefaultDevice(_speakers));
        Assert.Equal(PlayerState.Paused, _player.Current.State);
        Assert.Equal(2, _breaking.Moves);
    }

    [Fact]
    public async Task The_player_can_be_asked_for_more_while_a_device_is_slow_to_open()
    {
        using var opens = new ManualResetEventSlim();
        using var isOpening = new ManualResetEventSlim();
        var slow = new CaptureDevice(new AudioDevice("3", "Slow"), Rate, Opening: () =>
        {
            isOpening.Set();
            opens.Wait(TimeSpan.FromSeconds(20));
        });
        _capture.Devices = [_speakers, slow];
        await PlayAsync();
        ListenThroughMove(() => _player.SetOutputDevice(slow.Device), isOver: () => isOpening.IsSet);

        _player.Seek(TimeSpan.FromSeconds(5)); // each returns at once
        _player.Pause();
        _time.Advance(TimeSpan.FromSeconds(10)); // more than a fade may take
        var held = _player.HoldNextAsync();
        Assert.False(held.IsCompleted);
        opens.Set();
        ListenUntil(() => held.IsCompleted, "all has run");

        ListenUntil(() => _player.Current is { State: PlayerState.Paused, Position.TotalSeconds: 5 } && _engine.Position.TotalSeconds == 5, "it is paused there");
        Assert.Null(_player.Current.LastError);
    }

    [Fact]
    public async Task What_the_old_device_reports_while_the_other_opens_does_not_stop_playback()
    {
        using var isTold = new ManualResetEventSlim();
        _capture.DeviceLost += (_, _) => isTold.Set(); // the engine was told before
        var other = new CaptureDevice(new AudioDevice("3", "Other"), Rate, Opening: () =>
        {
            _capture.SimulateDeviceLost("The old one is gone.");
            isTold.Wait(TimeSpan.FromSeconds(20));
        });
        _capture.Devices = [_speakers, other];
        await PlayAsync();

        MoveTo(other);
        await _player.HoldNextAsync(); // the report has been looked at

        Assert.True(isTold.IsSet);
        Assert.Equal((PlayerState.Playing, null), (_player.Current.State, _player.Current.LastError));
        ListenUntil(() => _heard.Count >= 2 * Rate, "it plays on");
        AssertNothingIsLostOrRepeated();
    }

    [Fact]
    public async Task A_fade_gets_its_time_again_on_a_device_that_was_slow_to_open()
    {
        var slow = new CaptureDevice(new AudioDevice("3", "Slow"), Rate, Opening: () => _time.Advance(TimeSpan.FromSeconds(10)));
        _capture.Devices = [_speakers, slow];
        await PlayAsync();
        Do(player => player.Pause(), PlayerState.Paused);
        Listen(4800);

        MoveTo(slow);
        ListenToSilence();

        WaitUntil(() => _player.Current.Position == _engine.Position && _engine.IsFadedOut, "the pause is over");
        AssertNothingIsLostOrRepeated(); // the output was not given up
        Assert.Equal(Rate + (Rate / 2), _heard.Count, tolerance: 2.0);
    }

    [Fact]
    public async Task A_device_that_does_not_open_stops_what_plays_with_the_reason()
    {
        var broken = new CaptureDevice(new AudioDevice("3", "Broken"), Rate, FailsToOpen: true);
        _capture.Devices = [_speakers, broken];
        await PlayAsync();

        MoveTo(broken);

        WaitUntil(() => _player.Current.LastError is not null, "it has failed");
        Assert.Equal((PlayerState.Stopped, AudioError.NoOutputDevice), (_player.Current.State, _player.Current.LastError!.Error));
        MoveTo(null);
        Assert.Null((await _player.OpenAsync(_files.Paths[1])).LastError);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the same device at another rate
    public async Task A_device_that_does_not_open_leaves_a_paused_track_at_its_place_and_says_so(bool isAnotherRate)
    {
        if (isAnotherRate) _player.SetOutputDevice(_headphones.Device, isExclusive: true);
        await PlayAsync();
        Do(player => player.Pause(), PlayerState.Paused);
        ListenToSilence();
        WaitUntil(() => _player.Current.Position == _engine.Position && _engine.IsFadedOut, "the pause is over");
        var at = _player.Current.Position;
        List<OutputLoss?> losses = [];
        _player.Changed += (_, snapshot) => losses.Add(snapshot.OutputLoss);
        _capture.Devices = [_speakers, _headphones with { IsTaken = true }];

        _player.SetOutputDevice(_headphones.Device, isExclusive: isAnotherRate, isAnotherRate ? new FixedRate(2 * Rate) : null);

        await _player.HoldNextAsync();
        Assert.Equal((PlayerState.Paused, at, null), (_player.Current.State, _player.Current.Position, _player.Current.LastError));
        Assert.Equal(new OutputLoss("Headphones", IsThere: true), _player.Current.OutputLoss);
        Assert.Single(losses.OfType<OutputLoss>()); // told once

        _capture.Devices = [_speakers, _headphones];
        Do(player => player.Play(), PlayerState.Playing);
        Assert.Equal((_headphones, at, null), (_capture.OpenDevice, _player.Current.Position, _player.Current.OutputLoss));
    }

    // ------------------------------------------------------------------ a device that is missing

    private static readonly AudioDevice Gone = new("9", "Gone");

    [Fact]
    public async Task Playback_says_that_the_chosen_device_is_missing_from_its_start_until_it_stops()
    {
        using var recorder = new SnapshotRecorder(_player);
        _player.SetOutputDevice(Gone);
        await PlayAsync();

        Assert.Equal("Gone", _player.Current.MissingDevice);
        Do(player => player.Pause(), PlayerState.Paused);
        ListenToSilence();
        Do(player => player.Play(), PlayerState.Playing);
        ListenUntil(() => _last.Gain == 1, "it plays again");
        await _player.OpenAsync(_files.Paths[1]);
        Assert.All(recorder.Seen, seen => Assert.Equal("Gone", seen.Snapshot.MissingDevice));
        Assert.Equal(_speakers, _capture.OpenDevice);
        ListenUntil(() => _last is { File: 1, Gain: 1 }, "the other plays");
        Assert.Equal(1, _breaking.Moves); // the one that found nothing open

        Do(player => player.Stop(), PlayerState.Stopped);
        Assert.Null(_player.Current.MissingDevice);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Each_start_tries_the_chosen_device_again(bool isStillFading)
    {
        _player.SetOutputDevice(Gone);
        await PlayAsync(0.1);
        Do(player => player.Stop(), PlayerState.Stopped);
        if (!isStillFading)
        {
            ListenToSilence();
            WaitUntil(() => _capture.Format == default, "it is closed");
        }

        var back = new CaptureDevice(Gone, Rate);
        _capture.Devices = [_speakers, back];

        Do(player => player.Play(), PlayerState.Playing);

        Assert.Equal(back, _capture.OpenDevice);
        Assert.Null(_player.Current.MissingDevice);
    }

    [Fact]
    public async Task So_does_a_resume_after_a_pause_but_nothing_moves_by_itself()
    {
        _player.SetOutputDevice(Gone);
        await PlayAsync();
        var back = new CaptureDevice(Gone, Rate);
        _capture.Devices = [_speakers, back];
        ListenUntil(() => _heard.Count >= Rate * 3 / 2, "it plays on");
        Assert.Equal(_speakers, _capture.OpenDevice);
        Do(player => player.Pause(), PlayerState.Paused);
        ListenToSilence();
        WaitUntil(() => _player.Current.Position == _engine.Position, "the pause is over");

        Do(player => player.Play(), PlayerState.Playing);

        Assert.Equal(back, _capture.OpenDevice);
        Assert.Null(_player.Current.MissingDevice);
        ListenUntil(() => _last.Gain == 1, "it plays in full again");
        AssertNothingIsLostOrRepeated();
    }

    [Fact]
    public async Task A_file_that_opens_paused_says_it_when_it_plays()
    {
        _player.SetOutputDevice(Gone);
        var opened = await _player.OpenPausedAsync(_files.Paths[0], TimeSpan.FromSeconds(2));

        Assert.Equal((PlayerState.Paused, null), (opened.State, opened.MissingDevice));
        Do(player => player.Play(), PlayerState.Playing);
        Assert.Equal("Gone", _player.Current.MissingDevice);
    }

    [Fact]
    public async Task Another_choice_while_playing_that_is_missing_too_says_so_and_plays_on()
    {
        await PlayAsync();
        MoveTo(new CaptureDevice(Gone, Rate));
        WaitUntil(() => _player.Current.MissingDevice == "Gone", "it says so");
        ListenUntil(() => _heard.Count >= 2 * Rate, "it plays on");
        AssertNothingIsLostOrRepeated();

        MoveTo(null);
        WaitUntil(() => _player.Current.MissingDevice is null, "nothing is missing");
    }
}
