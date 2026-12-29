using Kitara.Audio;
using Kitara.Audio.Tests;
using Kitara.Playback;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Playback.Tests;

/// <summary>Playback's single-file player, with the real Audio engine over capture output.</summary>
public sealed class PlayerTests : IDisposable
{
    private readonly string _folder = TestMedia.TempFolder();
    private readonly CaptureAudioOutput _capture = new();
    private readonly AudioEngine _engine;
    private readonly Player _player;
    private readonly SnapshotRecorder _recorder;

    public PlayerTests()
    {
        _engine = new AudioEngine(_capture, NullLogger<AudioEngine>.Instance);
        _player = new Player(_engine, NullLogger<Player>.Instance);
        _recorder = new SnapshotRecorder(_player);
    }

    public void Dispose()
    {
        _recorder.Dispose();
        _player.Dispose();
        _engine.Dispose();
        _capture.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void A_new_player_has_no_file()
    {
        Assert.Equal(PlayerState.NoFile, _player.Current.State);
        Assert.Null(_player.Current.Path);
    }

    [Fact]
    public async Task Opening_a_file_starts_playing_it()
    {
        var path = TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 96_000);

        await _player.OpenAsync(path);

        var playing = _recorder.WaitFor(s => s.State == PlayerState.Playing);
        Assert.Equal(path, playing.Path);
        Assert.Equal(TimeSpan.FromSeconds(2), playing.Duration);
        Assert.Null(playing.LastError);
        Assert.Equal(PlayerState.Playing, _player.Current.State);
        // The output really runs: the capture output hands back the file's frames.
        Assert.True(_capture.Drain(new float[4800 * 2]) > 0);
    }

    [Fact]
    public async Task Pause_then_resume_goes_paused_then_playing_and_each_change_is_a_snapshot_event_on_playbacks_thread()
    {
        var path = TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 96_000);
        await _player.OpenAsync(path);
        _recorder.WaitFor(s => s.State == PlayerState.Playing);

        _player.Pause();
        var paused = _recorder.WaitFor(s => s.State == PlayerState.Paused);
        Assert.Equal(path, paused.Path);
        _capture.PlayFadeOut();
        Assert.Equal(0, _capture.Drain(new float[480 * 2])); // a paused output consumes nothing

        _recorder.Clear();
        _player.TogglePlayPause();
        _recorder.WaitFor(s => s.State == PlayerState.Playing);
        _player.TogglePlayPause();
        _recorder.WaitFor(s => s.State == PlayerState.Paused);
        _player.Play();
        _recorder.WaitFor(s => s.State == PlayerState.Playing);

        Assert.All(_recorder.Seen, seen => Assert.Equal(Player.ThreadName, seen.Thread));
    }

    [Fact]
    public async Task Position_comes_from_frames_the_output_consumed()
    {
        var path = TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 96_000);
        await _player.OpenAsync(path);
        _recorder.WaitFor(s => s.State == PlayerState.Playing);

        // Nothing consumed yet: still at 0 however long decoding has run.
        Assert.Equal(TimeSpan.Zero, _player.Current.Position);
        var taken = 0;
        while (taken < 24_000) taken += _capture.Drain(new float[(24_000 - taken) * 2]);

        _recorder.WaitFor(s => s.Position == TimeSpan.FromSeconds(0.5));
    }

    /// <summary>Takes exactly <paramref name="frames"/> frames from the capture output, as a device would play them.</summary>
    private void Take(int frames)
    {
        var buffer = new float[4800 * 2];
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (frames > 0)
        {
            Assert.True(DateTime.UtcNow < deadline, "the output ran dry");
            var n = _capture.Drain(buffer.AsSpan(0, Math.Min(frames, 4800) * 2));
            frames -= n;
            if (n == 0) Thread.Sleep(1);
        }
    }

    /// <summary>Drains the capture output until the player leaves the playing state.</summary>
    private void PlayOut()
    {
        var buffer = new float[4800 * 2];
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (_player.Current.State == PlayerState.Playing)
        {
            Assert.True(DateTime.UtcNow < deadline, "the track did not end");
            if (_capture.Drain(buffer) == 0) Thread.Sleep(1);
        }
    }

    [Fact]
    public async Task A_file_opened_paused_waits_at_the_position_without_playing_and_play_goes_on_from_there()
    {
        var path = TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 96_000);

        var opened = await _player.OpenPausedAsync(path, TimeSpan.FromSeconds(1.5));

        Assert.Equal((PlayerState.Paused, path, TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(2)), (opened.State, opened.Path, opened.Position, opened.Duration));
        Assert.Equal(0, _capture.Drain(new float[480 * 2]));
        Assert.DoesNotContain(_recorder.Seen, seen => seen.Snapshot.State == PlayerState.Playing);

        _player.Play();
        _recorder.WaitFor(s => s.State == PlayerState.Playing && s.Position == TimeSpan.FromSeconds(1.5));
        Take(12_000);
        _recorder.WaitFor(s => s.Position == TimeSpan.FromSeconds(1.75));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)] // the length: nothing is left to play
    [InlineData(60)] // the file became shorter
    public async Task A_file_opened_paused_is_stopped_when_it_cannot_wait_at_the_position(double seconds)
    {
        var path = TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 96_000);

        var opened = await _player.OpenPausedAsync(path, TimeSpan.FromSeconds(seconds));

        Assert.Equal((PlayerState.Stopped, TimeSpan.Zero), (opened.State, opened.Position));
        Assert.True(opened.HasPlayableFile);
        _player.Play();
        _recorder.WaitFor(s => s.State == PlayerState.Playing && s.Position == TimeSpan.Zero);
    }

    [Fact]
    public async Task A_missing_file_opened_paused_fails_with_its_error()
    {
        var opened = await _player.OpenPausedAsync(Path.Combine(_folder, "missing.wav"), TimeSpan.FromSeconds(1));

        Assert.Equal(PlayerState.Stopped, opened.State);
        Assert.Equal(AudioError.UnreadableFile, opened.LastError?.Error);
    }

    [Fact]
    public async Task Stop_goes_to_stopped_at_zero_and_keeps_the_file()
    {
        var path = TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 96_000);
        await _player.OpenAsync(path);
        _recorder.WaitFor(s => s.State == PlayerState.Playing);
        Take(24_000);
        _recorder.WaitFor(s => s.Position == TimeSpan.FromSeconds(0.5));

        _player.Stop();

        var stopped = _recorder.WaitFor(s => s.State == PlayerState.Stopped);
        Assert.Equal(TimeSpan.Zero, stopped.Position);
        Assert.Equal(path, stopped.Path);
        Assert.Equal(TimeSpan.FromSeconds(2), stopped.Duration);
        Assert.Null(stopped.LastError);
        _capture.PlayFadeOut();
        Assert.Equal(0, _capture.Drain(new float[480 * 2])); // nothing plays
    }

    [Fact]
    public async Task The_end_of_the_track_goes_to_stopped_at_zero()
    {
        var path = TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 24_000);
        await _player.OpenAsync(path);
        _recorder.WaitFor(s => s.State == PlayerState.Playing);

        PlayOut();

        var stopped = _recorder.WaitFor(s => s.State == PlayerState.Stopped);
        Assert.Equal(TimeSpan.Zero, stopped.Position);
        Assert.Equal(path, stopped.Path);
        Assert.Null(stopped.LastError);
    }

    [Fact]
    public async Task Play_from_stopped_starts_at_zero()
    {
        // The frames that play after Play must be the file's first frames.
        var path = TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 96_000);
        await _player.OpenAsync(path);
        _recorder.WaitFor(s => s.State == PlayerState.Playing);
        var first = new float[480 * 2];
        Assert.Equal(480, _capture.Drain(first));
        Take(48_000 - 480);
        _player.Stop();
        _recorder.WaitFor(s => s.State == PlayerState.Stopped);
        _recorder.Clear();
        _capture.PlayFadeOut();

        _player.Play();

        var playing = _recorder.WaitFor(s => s.State == PlayerState.Playing);
        Assert.Equal(TimeSpan.Zero, playing.Position);
        var again = new float[480 * 2];
        var taken = 0;
        Assert.True(SpinWait.SpinUntil(() => (taken = _capture.Drain(again)) > 0, TimeSpan.FromSeconds(10)));
        Assert.Equal(480, taken);
        Assert.Equal(first, again);
        _recorder.WaitFor(s => s.Position == TimeSpan.FromSeconds(0.01));
    }

    [Fact]
    public async Task Seek_while_playing_keeps_playing_from_the_new_position()
    {
        var path = TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 96_000);
        await _player.OpenAsync(path);
        _recorder.WaitFor(s => s.State == PlayerState.Playing);
        _recorder.Clear();

        _player.Seek(TimeSpan.FromSeconds(1.25));

        var seeked = _recorder.WaitFor(s => s.Position == TimeSpan.FromSeconds(1.25));
        Assert.Equal(PlayerState.Playing, seeked.State);
        Take(12_000);
        _recorder.WaitFor(s => s.Position == TimeSpan.FromSeconds(1.5));
    }

    [Fact]
    public async Task Seek_while_paused_stays_paused_at_the_new_position()
    {
        var path = TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 96_000);
        await _player.OpenAsync(path);
        _recorder.WaitFor(s => s.State == PlayerState.Playing);
        _player.Pause();
        _recorder.WaitFor(s => s.State == PlayerState.Paused);
        _recorder.Clear();

        _player.Seek(TimeSpan.FromSeconds(1.5));

        var seeked = _recorder.WaitFor(s => s.Position == TimeSpan.FromSeconds(1.5));
        Assert.Equal(PlayerState.Paused, seeked.State);
        _capture.PlayFadeOut();
        Assert.Equal(0, _capture.Drain(new float[480 * 2]));
        _player.Play();
        _recorder.WaitFor(s => s.State == PlayerState.Playing);
        PlayOut(); // the remaining half second plays, then the track ends
        Assert.Equal(PlayerState.Stopped, _recorder.WaitFor(s => s.State == PlayerState.Stopped).State);
    }

    [Fact]
    public async Task Seek_is_clamped_to_the_track_and_ignored_while_stopped()
    {
        var path = TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 96_000);
        await _player.OpenAsync(path);
        _recorder.WaitFor(s => s.State == PlayerState.Playing);
        _player.Pause();
        _recorder.WaitFor(s => s.State == PlayerState.Paused);

        _player.Seek(TimeSpan.FromSeconds(-3));
        _recorder.WaitFor(s => s.State == PlayerState.Paused && s.Position == TimeSpan.Zero);
        _player.Stop();
        _recorder.WaitFor(s => s.State == PlayerState.Stopped);
        _recorder.Clear();
        _player.Seek(TimeSpan.FromSeconds(1));
        _player.Pause(); // a no-op, queued after the seek: once it has run, the seek has too
        await _player.OpenAsync(Path.Combine(_folder, "missing.flac"));

        Assert.DoesNotContain(_recorder.Seen, seen => seen.Snapshot.Position != TimeSpan.Zero);
    }

    [Fact]
    public async Task Seek_works_in_a_file_whose_length_is_unknown()
    {
        var path = TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 3 * 48000);
        using var player = new Player(new UnknownLengthEngine(_engine), NullLogger<Player>.Instance);
        using var recorder = new SnapshotRecorder(player);
        await player.OpenAsync(path);
        var playing = recorder.WaitFor(s => s.State == PlayerState.Playing);
        Assert.Equal(TimeSpan.Zero, playing.Duration); // unknown
        recorder.Clear();

        player.Seek(TimeSpan.FromSeconds(2));

        var seeked = recorder.WaitFor(s => s.Position != TimeSpan.Zero);
        Assert.Equal(TimeSpan.FromSeconds(2), seeked.Position);
        Assert.Equal(PlayerState.Playing, seeked.State);
    }

    [Fact]
    public async Task A_length_that_becomes_known_after_the_open_updates_the_snapshot()
    {
        var path = TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 3 * 48000);
        var engine = new UnknownLengthEngine(_engine);
        using var player = new Player(engine, NullLogger<Player>.Instance);
        using var recorder = new SnapshotRecorder(player);
        await player.OpenAsync(path);
        recorder.WaitFor(s => s.State == PlayerState.Playing && s.Duration == TimeSpan.Zero);

        engine.RaiseDurationChanged(TimeSpan.FromSeconds(3));

        var known = recorder.WaitFor(s => s.Duration != TimeSpan.Zero);
        Assert.Equal(TimeSpan.FromSeconds(3), known.Duration);
        Assert.Equal(PlayerState.Playing, known.State);
        Assert.Equal(path, known.Path);
    }

    [Fact]
    public async Task A_length_found_for_the_previous_file_does_not_change_the_new_files_snapshot()
    {
        var first = TestMedia.WriteToneWav(_folder, "first.wav", 48000, 3 * 48000);
        var second = TestMedia.WriteToneWav(_folder, "second.wav", 48000, 3 * 48000);
        var engine = new UnknownLengthEngine(_engine);
        using var player = new Player(engine, NullLogger<Player>.Instance);
        using var recorder = new SnapshotRecorder(player);
        await player.OpenAsync(first);
        recorder.WaitFor(s => s.State == PlayerState.Playing && s.Path == first);

        // The length is reported while the first file is open, but reaches Playback after the second open.
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        EventHandler<PlayerSnapshot> hold = (_, s) =>
        {
            if (s.State != PlayerState.Paused || s.Path != first) return;
            held.Set();
            release.Wait(TimeSpan.FromSeconds(10));
        };
        player.Changed += hold;
        player.Pause();
        Assert.True(held.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        var open = player.OpenAsync(second);
        engine.RaiseDurationChanged(TimeSpan.FromSeconds(7));
        release.Set();
        await open;
        player.Changed -= hold;

        player.Pause(); // queued after the stale length
        recorder.WaitFor(s => s.State == PlayerState.Paused && s.Path == second);
        Assert.DoesNotContain(recorder.Seen, seen => seen.Snapshot.Duration == TimeSpan.FromSeconds(7));
    }

    /// <summary>
    /// The real engine, except that it reports every file's length as unknown (zero), as it does
    /// for a stream whose container and packets give no length.
    /// </summary>
    private sealed class UnknownLengthEngine(IAudioEngine inner) : IAudioEngine
    {
        public AudioOpenResult Open(string path) => WithoutLength(inner.Open(path));

        public AudioOpenResult Prepare(string path) => WithoutLength(inner.Prepare(path));

        private static AudioOpenResult WithoutLength(AudioOpenResult result)
        {
            return result.File is null ? result : result with { File = result.File with { Duration = TimeSpan.Zero } };
        }

        public AudioError Play(TimeSpan fadeIn) => inner.Play(fadeIn);
        public void FadeOut(TimeSpan length) => inner.FadeOut(length);
        public bool IsFadedOut => inner.IsFadedOut;
        public void SwitchToPrepared() => inner.SwitchToPrepared();
        public AudioError Pause() => inner.Pause();
        public void Seek(TimeSpan position) => inner.Seek(position);
        public void SetVolume(double gain) => inner.SetVolume(gain);
        public void Close() => inner.Close();
        public TimeSpan Position => inner.Position;
        public bool HasEnded => inner.HasEnded;

        public event EventHandler? Ended
        {
            add => inner.Ended += value;
            remove => inner.Ended -= value;
        }

        public event EventHandler? FadedOut
        {
            add => inner.FadedOut += value;
            remove => inner.FadedOut -= value;
        }

        public event EventHandler<AudioFailedEventArgs>? Failed
        {
            add => inner.Failed += value;
            remove => inner.Failed -= value;
        }

        public event EventHandler<TimeSpan>? DurationChanged;

        /// <summary>Reports the open file's length, as the engine does once it has counted it.</summary>
        public void RaiseDurationChanged(TimeSpan duration) => DurationChanged?.Invoke(this, duration);

        public void Dispose() { } // the test class owns the inner engine
    }

    [Fact]
    public async Task Opening_a_second_file_while_one_plays_replaces_it_and_plays_the_new_one()
    {
        var first = TestMedia.WriteToneWav(_folder, "first.wav", 48000, 96_000);
        var second = TestMedia.WriteToneWav(_folder, "second.wav", 48000, 12_000);
        await _player.OpenAsync(first);
        _recorder.WaitFor(s => s.State == PlayerState.Playing && s.Path == first);
        Assert.True(_capture.Drain(new float[4800 * 2]) > 0);

        await _player.OpenAsync(second);

        var playing = _recorder.WaitFor(s => s.State == PlayerState.Playing && s.Path == second);
        Assert.Equal(TimeSpan.FromSeconds(0.25), playing.Duration);
        // What the output hands back from now on is the fade out of the first and then the second file: exactly its 12,000 frames, then the end.
        Take(24_000);
        var drained = 0;
        var buffer = new float[1024 * 2];
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (_player.Current.State != PlayerState.Stopped)
        {
            Assert.True(DateTime.UtcNow < deadline, "the second file never ended");
            drained += _capture.Drain(buffer);
        }
        Assert.Equal(12_000, drained);
        Assert.Equal(second, _player.Current.Path);
    }

    [Fact]
    public async Task A_device_failure_of_the_previous_file_that_arrives_after_a_new_open_does_not_stop_the_new_file()
    {
        var first = TestMedia.WriteToneWav(_folder, "first.wav", 48000, 96_000);
        var second = TestMedia.WriteToneWav(_folder, "second.wav", 48000, 96_000);
        await _player.OpenAsync(first);
        _recorder.WaitFor(s => s.State == PlayerState.Playing && s.Path == first);

        // Hold Playback's thread inside the Paused event, so what follows queues up behind it.
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        EventHandler<PlayerSnapshot> hold = (_, s) =>
        {
            if (s.State != PlayerState.Paused || s.Path != first) return;
            held.Set();
            release.Wait(TimeSpan.FromSeconds(10));
        };
        _player.Changed += hold;
        _player.Pause();
        Assert.True(held.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));

        // The new open is queued first; the old device's loss reaches Playback only after it.
        var open = _player.OpenAsync(second);
        using var failed = new ManualResetEventSlim();
        _engine.Failed += (_, _) => failed.Set();
        _capture.SimulateDeviceLost("the old device went away");
        Assert.True(failed.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        release.Set();
        await open;
        _player.Changed -= hold;

        _player.Pause(); // queued after the stale failure: once it has run, so has the failure
        var after = _recorder.WaitFor(s => s.Path == second && (s.State == PlayerState.Paused || s.LastError is not null));
        Assert.Null(after.LastError);
        Assert.Equal(PlayerState.Paused, after.State);
    }

    [Fact]
    public async Task An_open_failure_leaves_the_player_stopped_with_the_error_in_the_snapshot()
    {
        var missing = Path.Combine(_folder, "missing.flac");

        await _player.OpenAsync(missing);

        var stopped = _recorder.WaitFor(s => s.LastError is not null);
        Assert.Equal(PlayerState.Stopped, stopped.State);
        Assert.Equal(AudioError.UnreadableFile, stopped.LastError!.Error);
        Assert.Equal(missing, stopped.LastError.Path);
    }

    [Fact]
    public async Task Playing_and_failures_are_logged()
    {
        var logger = new ListLogger<Player>();
        using var player = new Player(_engine, logger);
        var path = TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 4800);
        var missing = Path.Combine(_folder, "missing.flac");

        await player.OpenAsync(path);
        await player.OpenAsync(missing);

        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Information && e.Message == $"Playing {path}");
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains(missing) && e.Message.Contains(nameof(AudioError.UnreadableFile)));
    }
}
