using Kitara.Audio;

namespace Kitara.Audio.Tests;

/// <summary>The audio output seam, exercised through the capture output and miniaudio's null backend.</summary>
public sealed class AudioOutputTests
{
    private const int Channels = 2;

    /// <summary>A 440/660 Hz stereo tone, the same left/right pair the Audio engine spike used.</summary>
    private static float[] Tone(int sampleRate, int frames)
    {
        var samples = new float[frames * Channels];
        for (var i = 0; i < frames; i++)
        {
            samples[i * Channels] = 0.4f * MathF.Sin(2 * MathF.PI * 440 * i / sampleRate);
            samples[i * Channels + 1] = 0.4f * MathF.Sin(2 * MathF.PI * 660 * i / sampleRate);
        }
        return samples;
    }

    [Fact]
    public void A_tone_written_through_the_seam_comes_back_from_the_capture_output_frame_for_frame()
    {
        using var capture = new CaptureAudioOutput();
        IAudioOutput output = capture;
        var open = output.Open(new AudioFormat(44100, Channels));
        Assert.True(open.Succeeded);
        Assert.Equal(new AudioFormat(44100, Channels), open.Format);
        Assert.True(output.Start().Succeeded);

        // Three seconds: more than the ring holds, so writing and draining take turns.
        var tone = Tone(44100, 3 * 44100);
        var captured = new float[tone.Length];
        int written = 0, drained = 0;
        while (drained < 3 * 44100)
        {
            written += output.Write(tone.AsSpan(written * Channels, Math.Min(10_000, 3 * 44100 - written) * Channels), deck: 0);
            drained += capture.Drain(captured.AsSpan(drained * Channels));
        }

        Assert.Equal(tone, captured);
        Assert.Equal(3 * 44100, output.FramesConsumed);
    }

    [Fact]
    public void Frames_consumed_counts_only_what_the_consumer_took()
    {
        using var capture = new CaptureAudioOutput();
        IAudioOutput output = capture;
        Assert.True(output.Open(new AudioFormat(48000, Channels)).Succeeded);
        Assert.True(output.Start().Succeeded);

        Assert.Equal(1000, output.Write(Tone(48000, 1000), deck: 0));
        Assert.Equal(0, output.FramesConsumed);
        Assert.Equal(300, capture.Drain(new float[300 * Channels]));
        Assert.Equal(300, output.FramesConsumed);
    }

    [Fact]
    public void A_flush_leaves_no_stale_frames_but_keeps_frames_written_after_it()
    {
        using var capture = new CaptureAudioOutput();
        IAudioOutput output = capture;
        Assert.True(output.Open(new AudioFormat(48000, Channels)).Succeeded);
        Assert.True(output.Start().Succeeded);
        var tone = Tone(48000, 2000);

        output.Write(tone.AsSpan(0, 1000 * Channels), deck: 0);
        output.Flush([], deck: 0);
        output.Write(tone.AsSpan(1000 * Channels), deck: 0);

        var captured = new float[2000 * Channels];
        Assert.Equal(1000, capture.Drain(captured));
        Assert.Equal(tone.AsSpan(1000 * Channels).ToArray(), captured.AsSpan(0, 1000 * Channels).ToArray());
        Assert.Equal(1000, output.FramesConsumed);
    }

    [Fact]
    public void The_ring_holds_about_one_second_at_the_output_rate()
    {
        using IAudioOutput output = new CaptureAudioOutput();
        Assert.True(output.Open(new AudioFormat(96000, Channels)).Succeeded);
        Assert.Equal(96000, output.Write(new float[100_000 * Channels], deck: 0));
        Assert.Equal(0, output.Write(new float[1 * Channels], deck: 0));
    }

    [Fact]
    public void The_null_backend_opens_starts_stops_closes_and_reopens()
    {
        using IAudioOutput output = new NullAudioOutput();
        for (var round = 0; round < 2; round++)
        {
            var open = output.Open(new AudioFormat(0, Channels));
            Assert.True(open.Succeeded, $"open failed: {open.Error}");
            Assert.True(open.Format.SampleRate > 0);
            Assert.Equal(0, output.FramesConsumed);

            Assert.Equal(4800, output.Write(Tone(open.Format.SampleRate, 4800), deck: 0));
            Assert.True(output.Start().Succeeded);
            Assert.True(SpinWait.SpinUntil(() => output.FramesConsumed == 4800, TimeSpan.FromSeconds(5)),
                $"consumed {output.FramesConsumed} of 4800");

            Assert.True(output.Stop().Succeeded);
            output.Write(Tone(open.Format.SampleRate, 4800), deck: 0);
            Thread.Sleep(50); // the null device would consume within one period if it were running
            Assert.Equal(4800, output.FramesConsumed);
            output.Close();
        }
    }

    [Fact]
    public void Starting_an_output_that_is_not_open_reports_not_open()
    {
        using IAudioOutput output = new NullAudioOutput();
        Assert.Equal(AudioOutputError.NotOpen, output.Start().Error);
        Assert.Equal(0, output.Write(Tone(48000, 10), deck: 0));
    }

    [Fact]
    public async Task Device_lost_is_reported_to_subscribers_with_its_message()
    {
        using var capture = new CaptureAudioOutput();
        IAudioOutput output = capture;
        Assert.True(output.Open(new AudioFormat(48000, Channels)).Succeeded);
        Assert.True(output.Start().Succeeded);
        var lost = new TaskCompletionSource<AudioOutputErrorEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        output.DeviceLost += (_, e) => lost.TrySetResult(e);

        capture.SimulateDeviceLost("unplugged");

        var e = await lost.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(AudioOutputError.DeviceLost, e.Error);
        Assert.Equal("unplugged", e.Message);
        Assert.Equal(0, capture.Drain(new float[10 * Channels])); // a lost device consumes nothing
    }

    [Fact]
    public async Task A_backend_error_is_reported_to_subscribers_with_its_message()
    {
        using var capture = new CaptureAudioOutput();
        IAudioOutput output = capture;
        Assert.True(output.Open(new AudioFormat(48000, Channels)).Succeeded);
        var failed = new TaskCompletionSource<AudioOutputErrorEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        output.Error += (_, e) => failed.TrySetResult(e);

        capture.SimulateError("backend hiccup");

        var e = await failed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(AudioOutputError.DeviceFailed, e.Error);
        Assert.Equal("backend hiccup", e.Message);
    }

    [Fact]
    public async Task Disposing_from_an_event_handler_does_not_hang()
    {
        var capture = new CaptureAudioOutput();
        IAudioOutput output = capture;
        Assert.True(output.Open(new AudioFormat(48000, Channels)).Succeeded);
        var disposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        output.DeviceLost += (_, _) => { output.Dispose(); disposed.TrySetResult(); };

        capture.SimulateDeviceLost("gone");

        await disposed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        output.Dispose(); // a second dispose is harmless
    }

    /// <summary>An output whose notification thread ends before the call that wakes it has returned.</summary>
    private sealed class LateToWake() : NativeAudioOutput(NativeMethods.BackendCapture)
    {
        private int _frees;

        public int Frees => Volatile.Read(ref _frees);

        public bool WasFreedTooEarly { get; private set; }

        public void Lose() => NativeMethods.ka_output_capture_raise(Handle, NativeMethods.EventDeviceLost, "gone");

        private protected override void Wake()
        {
            base.Wake();
            WasFreedTooEarly = SpinWait.SpinUntil(() => Frees > 0, TimeSpan.FromMilliseconds(300));
        }

        private protected override void Destroy()
        {
            Interlocked.Increment(ref _frees);
            base.Destroy();
        }
    }

    [Fact]
    public void An_output_is_freed_only_when_the_call_that_wakes_its_thread_has_returned()
    {
        var output = new LateToWake();
        output.Dispose();
        output.Dispose();
        Assert.False(output.WasFreedTooEarly);
        Assert.Equal(1, output.Frees);
    }

    [Fact]
    public void An_output_that_a_handler_disposes_is_freed_once_that_has_returned()
    {
        var output = new LateToWake();
        Assert.True(output.Open(new AudioFormat(48000, Channels)).Succeeded);
        var freesInHandler = -1;
        output.DeviceLost += (_, _) =>
        {
            output.Dispose();
            freesInHandler = output.Frees;
        };

        output.Lose();

        Assert.True(SpinWait.SpinUntil(() => output.Frees > 0, TimeSpan.FromSeconds(20)), "it is freed");
        output.Dispose();
        Assert.Equal((0, 1), (freesInHandler, output.Frees));
    }

    /// <summary>Whatever goes wrong here ends the process, on any system: a native object used after it was freed, or a thread that outlives it.</summary>
    [Fact]
    public void Many_outputs_can_be_made_used_and_disposed_at_the_same_time()
    {
        var failures = 0;
        var threads = Enumerable.Range(0, 4).Select(worker => new Thread(() =>
        {
            for (var round = 0; round < 60; round++)
            {
                using NativeAudioOutput output = (worker + round) % 2 == 0 ? new NullAudioOutput() : new CaptureAudioOutput();
                if (round % 3 == 0) continue; // disposed right after it was made
                var isRunning = output.Open(new AudioFormat(0, Channels)).Succeeded;
                output.Write(new float[480 * Channels], deck: 0);
                isRunning &= output.Start().Succeeded;
                if (output is CaptureAudioOutput capture) capture.SimulateDeviceLost("gone"); // its thread is busy with that when it is to end
                if (!isRunning) Interlocked.Increment(ref failures);
            }
        })).ToArray();
        foreach (var thread in threads) thread.Start();
        foreach (var thread in threads) thread.Join();
        Assert.Equal(0, failures);
    }
}
