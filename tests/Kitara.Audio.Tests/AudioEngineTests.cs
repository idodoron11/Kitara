using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Audio.Tests;

/// <summary>The Audio engine (decode with Kitara's FFmpeg, resample, write to the output) over capture output.</summary>
public sealed class AudioEngineTests : IDisposable
{
    private readonly string _folder = TestMedia.TempFolder();

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>Plays the open file to its end, taking every frame from the capture output.</summary>
    internal static float[] PlayToEnd(IAudioEngine engine, CaptureAudioOutput capture)
    {
        using var ended = new ManualResetEventSlim();
        engine.Ended += (_, _) => ended.Set();
        if (engine.HasEnded) ended.Set(); // a short file can be over before this listens: whoever waited for it to join has taken its frames meanwhile
        Assert.Equal(AudioError.None, engine.Play());
        var captured = new List<float>();
        var buffer = new float[4096 * 2];
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            Assert.True(DateTime.UtcNow < deadline, "the file did not end");
            var wasEnded = ended.IsSet; // read before draining: Ended means every frame was consumed
            var n = capture.Drain(buffer);
            captured.AddRange(buffer.AsSpan(0, n * 2));
            if (n == 0 && wasEnded) return [.. captured];
            if (n == 0) Thread.Sleep(1);
        }
    }

    [Fact]
    public void A_file_plays_to_its_end_and_its_decoded_length_matches_the_generated_length()
    {
        var path = TestMedia.WriteToneWav(_folder, "tone-48k.wav", 48000, 72_000);
        using var capture = new CaptureAudioOutput();
        using var engine = new AudioEngine(capture, NullLogger<AudioEngine>.Instance);

        var open = engine.Open(path);

        Assert.Equal(AudioError.None, open.Error);
        Assert.Equal(TimeSpan.FromSeconds(1.5), open.File!.Duration);
        Assert.Equal(48000, capture.Format.SampleRate);
        var frames = PlayToEnd(engine, capture);
        Assert.Equal(72_000 * 2, frames.Length);
        Assert.Equal(TimeSpan.FromSeconds(1.5), engine.Position);
    }

    [Fact]
    public void A_file_at_another_rate_is_resampled_to_the_output_rate()
    {
        // 44.1 kHz in, 48 kHz out (the capture output's rate, as a device's would be).
        var path = TestMedia.WriteToneWav(_folder, "tone-44k1.wav", 44100, 88_200);
        using var capture = new CaptureAudioOutput();
        using var engine = new AudioEngine(capture, NullLogger<AudioEngine>.Instance);

        var open = engine.Open(path);

        Assert.Equal(AudioError.None, open.Error);
        Assert.Equal(44100, open.File!.SampleRate);
        Assert.Equal(48000, capture.Format.SampleRate);
        var frames = PlayToEnd(engine, capture);
        // Two seconds at 48 kHz, give or take the resampler's edges (well under a millisecond).
        Assert.InRange(frames.Length / 2, 96_000 - 48, 96_000 + 48);
        // Still the 440 Hz tone on the left: count rising zero crossings over the middle second.
        var crossings = 0;
        for (var i = 48_000; i < 96_000 - 1 && i + 1 < frames.Length / 2; i++)
            if (frames[i * 2] < 0 && frames[(i + 1) * 2] >= 0) crossings++;
        Assert.InRange(crossings, 439, 441);
    }

    /// <summary>Drains exactly <paramref name="frames"/> frames from the capture output (it must be started).</summary>
    internal static float[] Take(CaptureAudioOutput capture, int frames)
    {
        var taken = new float[frames * 2];
        var got = 0;
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (got < frames)
        {
            Assert.True(DateTime.UtcNow < deadline, "the output ran dry");
            var n = capture.Drain(taken.AsSpan(got * 2));
            got += n;
            if (n == 0) Thread.Sleep(1);
        }
        return taken;
    }

    [Theory]
    [InlineData(0.75)]   // inside the first ring's worth: the stale frames are still queued
    [InlineData(3.21)]   // far ahead of what was decoded
    [InlineData(1.0)]
    public void A_seek_is_sample_exact_and_leaves_no_stale_frames(double seconds)
    {
        var path = TestMedia.WriteToneWav(_folder, "tone-5s.wav", 48000, 5 * 48000);
        float[] reference;
        using (var refCapture = new CaptureAudioOutput())
        using (var refEngine = new AudioEngine(refCapture, NullLogger<AudioEngine>.Instance))
        {
            Assert.Equal(AudioError.None, refEngine.Open(path).Error);
            reference = PlayToEnd(refEngine, refCapture);
        }
        using var capture = new CaptureAudioOutput();
        using var engine = new AudioEngine(capture, NullLogger<AudioEngine>.Instance);
        Assert.Equal(AudioError.None, engine.Open(path).Error);
        Assert.Equal(AudioError.None, engine.Play());
        Take(capture, 4800); // playing, with the ring full of what follows 0.1 s

        engine.Seek(TimeSpan.FromSeconds(seconds));

        var target = (int)Math.Round(seconds * 48000);
        Assert.Equal(TimeSpan.FromSeconds(seconds), engine.Position);
        var after = Take(capture, 9600);
        Assert.Equal(reference.AsSpan(target * 2, 9600 * 2).ToArray(), after);
        Assert.Equal(TimeSpan.FromSeconds(seconds + 0.2), engine.Position);
    }

    [Fact]
    public void A_seek_while_paused_stays_paused_and_resumes_at_the_new_position()
    {
        var path = TestMedia.WriteToneWav(_folder, "tone-3s.wav", 48000, 3 * 48000);
        using var capture = new CaptureAudioOutput();
        using var engine = new AudioEngine(capture, NullLogger<AudioEngine>.Instance);
        Assert.Equal(AudioError.None, engine.Open(path).Error);
        Assert.Equal(AudioError.None, engine.Play());
        Take(capture, 4800);
        Assert.Equal(AudioError.None, engine.Pause());

        engine.Seek(TimeSpan.FromSeconds(2));

        Assert.Equal(0, capture.Drain(new float[480 * 2])); // still paused
        Assert.Equal(TimeSpan.FromSeconds(2), engine.Position);
        Assert.Equal(AudioError.None, engine.Play());
        var frames = PlayToEnd(engine, capture);
        Assert.Equal(48000 * 2, frames.Length); // exactly the last second
        Assert.Equal(TimeSpan.FromSeconds(3), engine.Position);
    }

    [Fact]
    public void A_seek_in_a_resampled_file_lands_on_the_target()
    {
        // 44.1 kHz in, 48 kHz out: the tone's phase after the seek matches the phase at the target.
        var path = TestMedia.WriteToneWav(_folder, "tone-44k1.wav", 44100, 3 * 44100);
        using var capture = new CaptureAudioOutput();
        using var engine = new AudioEngine(capture, NullLogger<AudioEngine>.Instance);
        Assert.Equal(AudioError.None, engine.Open(path).Error);
        Assert.Equal(AudioError.None, engine.Play());

        engine.Seek(TimeSpan.FromSeconds(1.5));

        var after = Take(capture, 4800);
        // Skip the resampler's start-up edge, then compare with the generated 440 Hz left channel.
        for (var i = 480; i < 4800; i += 97)
        {
            var t = 1.5 + i / 48000.0;
            var expected = 0.4 * Math.Sin(2 * Math.PI * 440 * t);
            Assert.InRange(after[i * 2], expected - 0.01, expected + 0.01);
        }
    }

    [Fact]
    public void Forced_gen2_garbage_collections_during_playback_cause_no_underruns()
    {
        // A computer that gives this process no time for longer than the deck lasts causes underruns without any collection. Such a run proves nothing, so there is
        // another. None passes with an underrun, and one that Kitara or a long collection caused fails at once.
        var path = TestMedia.WriteToneWav(_folder, "tone-3s.wav", 48000, 3 * 48000);
        var halfOfDeck = BufferLengths.Normal / 2; // those who fill it and those who take from it can each be held up that long
        for (var run = 1; ; run++)
        {
            var (gen2, underruns, heldUp, collected) = PlayWhileCollecting(path);
            var result = $"{gen2} forced gen-2 collections during 3 s of playback, which stopped all threads for {collected.TotalMilliseconds:0} ms in all; "
                + $"{underruns} underrun frames; held up by something else for {heldUp.TotalMilliseconds:0} ms at most";
            TestContext.Current.SendDiagnosticMessage($"run {run}: {result}");
            if (underruns > 0 && heldUp > halfOfDeck && run < 5) continue;
            Assert.True(underruns == 0, result);
            Assert.True(gen2 >= 20, $"only {gen2} gen-2 collections ran: too few to prove anything");
            return;
        }
    }

    private static (int Gen2, long Underruns, TimeSpan HeldUp, TimeSpan Collected) PlayWhileCollecting(string path)
    {
        // The null backend consumes in real time, as a device does; capture cannot underrun.
        using var output = new NullAudioOutput();
        using var engine = new AudioEngine(output, NullLogger<AudioEngine>.Instance);
        using var ended = new ManualResetEventSlim();
        engine.Ended += (_, _) => ended.Set();
        Assert.Equal(AudioError.None, engine.Open(path).Error);

        var (gen2Before, collectedBefore) = (GC.CollectionCount(2), GC.GetTotalPauseDuration());
        using var stop = new CancellationTokenSource();
        var stress = new Thread(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                var garbage = new byte[200][];
                for (var i = 0; i < garbage.Length; i++) garbage[i] = new byte[64 * 1024];
                GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
                Thread.Sleep(10);
            }
        }) { IsBackground = true };
        var heldUp = TimeSpan.Zero;
        var watch = new Thread(() => heldUp = LongestHoldUp(output, stop.Token)) { IsBackground = true, Priority = ThreadPriority.AboveNormal }; // as the producer
        watch.Start();
        stress.Start();
        Assert.Equal(AudioError.None, engine.Play());

        var finished = ended.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        stop.Cancel();
        stress.Join();
        watch.Join();

        Assert.True(finished, "the file did not end");
        Assert.Equal(TimeSpan.FromSeconds(3), engine.Position);
        return (GC.CollectionCount(2) - gen2Before, output.UnderrunFrames, heldUp, GC.GetTotalPauseDuration() - collectedBefore);
    }

    /// <summary>
    /// The longest time for which a thread that only rests as the producer does didn't come to its turn, or for which the device didn't: the null one then takes all
    /// that it has missed at once. What collections took of it doesn't count: that they stop the sound is what the test is to find.
    /// </summary>
    private static TimeSpan LongestHoldUp(NullAudioOutput output, CancellationToken stop)
    {
        var (longest, looked, consumed, collected) = (TimeSpan.Zero, Stopwatch.GetTimestamp(), output.FramesConsumed, GC.GetTotalPauseDuration());
        while (!stop.IsCancellationRequested)
        {
            stop.WaitHandle.WaitOne(5);
            var (now, frames, collectedNow) = (Stopwatch.GetTimestamp(), output.FramesConsumed, GC.GetTotalPauseDuration());
            var (waited, taken) = (Stopwatch.GetElapsedTime(looked, now), TimeSpan.FromSeconds((frames - consumed) / (double)output.Format.SampleRate));
            longest = new[] { longest, waited - (collectedNow - collected), taken - (collectedNow - collected) }.Max();
            (looked, consumed, collected) = (now, frames, collectedNow);
        }

        return longest;
    }

    [Fact]
    public void Every_place_near_the_end_of_a_flac_file_is_found()
    {
        // Without a seek table, FFmpeg looks for a place by reading packets, and gives up on some near the end.
        var folder = TestMedia.TempFolder();
        try
        {
            var path = EncodedMedia.Write(Path.Combine(folder, "tone.flac"), "flac", "flac", 48000, 3 * 48000);
            using var capture = new CaptureAudioOutput();
            using var engine = new AudioEngine(capture, NullLogger<AudioEngine>.Instance);
            string? failure = null;
            engine.Failed += (_, e) => failure = e.Message;
            for (var fromEnd = 10; fromEnd <= 400; fromEnd += 10)
            {
                Assert.True(engine.Open(path).Succeeded);
                engine.Seek(TimeSpan.FromMilliseconds(3000 - fromEnd));
                engine.Play();
                var heard = Take(capture, fromEnd * 48);
                Assert.Null(failure);
                var tone = new float[heard.Length];
                EncodedMedia.Tone(tone, (3000 - fromEnd) * 48, fromEnd * 48, 48000);
                for (var i = 0; i < tone.Length; i++) Assert.Equal(tone[i], heard[i], 1e-3f);
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Seeks_while_playing_refill_the_output_before_it_runs_dry()
    {
        // The null backend consumes in real time, as a device does. A seek flushes the full ring:
        // the refill has to land before the device's next read, or the device plays silence.
        var path = TestMedia.WriteToneWav(_folder, "tone-5s.wav", 48000, 5 * 48000);
        using var output = new NullAudioOutput();
        using var engine = new AudioEngine(output, NullLogger<AudioEngine>.Instance);
        Assert.Equal(AudioError.None, engine.Open(path).Error);
        Assert.Equal(AudioError.None, engine.Play());
        Thread.Sleep(200);

        foreach (var seconds in new[] { 3.0, 1.0, 4.0, 0.5, 2.5, 1.5 })
        {
            engine.Seek(TimeSpan.FromSeconds(seconds));
            Thread.Sleep(150);
        }

        TestContext.Current.SendDiagnosticMessage($"{output.UnderrunFrames} underrun frames over six seeks");
        Assert.Equal(0, output.UnderrunFrames);
        Assert.InRange(engine.Position, TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void A_device_that_reads_the_moment_a_seek_flushes_finds_the_new_frames()
    {
        var path = TestMedia.WriteToneWav(_folder, "tone-5s.wav", 48000, 5 * 48000);
        using var capture = new CaptureAudioOutput();
        var output = new ReadsAsItIsFlushed(capture);
        using var engine = new AudioEngine(output, NullLogger<AudioEngine>.Instance);
        Assert.Equal(AudioError.None, engine.Open(path).Error);
        Assert.Equal(AudioError.None, engine.Play());

        engine.Seek(TimeSpan.FromSeconds(3));
        engine.Seek(TimeSpan.FromSeconds(1)); // over a full ring again

        Assert.Equal([480, 480], output.FramesRead);
        Assert.Equal(TimeSpan.FromSeconds(1.01), engine.Position);
    }

    /// <summary>The capture output, with a device that reads one 10 ms period as soon as a flush returns.</summary>
    private sealed class ReadsAsItIsFlushed(CaptureAudioOutput capture) : ForwardingOutput(capture)
    {
        public List<int> FramesRead { get; } = [];

        public override int Flush(ReadOnlySpan<float> replacement, int deck)
        {
            var accepted = base.Flush(replacement, deck);
            FramesRead.Add(capture.Drain(new float[480 * 2]));
            return accepted;
        }
    }

    [Fact]
    public void A_prepared_file_takes_over_from_its_first_frame_without_an_underrun()
    {
        // The null backend consumes in real time, as a device does.
        var first = TestMedia.WriteToneWav(_folder, "first.wav", 48000, 3 * 48000);
        var second = TestMedia.WriteToneWav(_folder, "second.wav", 44100, 3 * 44100);
        using var output = new NullAudioOutput();
        using var engine = new AudioEngine(output, NullLogger<AudioEngine>.Instance);
        using var fadedOut = new AutoResetEvent(false);
        engine.FadedOut += (_, _) => fadedOut.Set();
        Assert.Equal(AudioError.None, engine.Open(first).Error);
        Assert.Equal(AudioError.None, engine.Play());

        for (var round = 0; round < 3; round++)
        {
            engine.FadeOut(TimeSpan.FromMilliseconds(80));
            Assert.Equal(44100, engine.Prepare(second).File!.SampleRate);
            Assert.True(fadedOut.WaitOne(TimeSpan.FromSeconds(10)));
            Assert.True(engine.IsFadedOut);
            engine.SwitchToPrepared();
            Assert.Equal(TimeSpan.Zero, engine.Position);
            Assert.Equal(AudioError.None, engine.Play());
            Assert.True(SpinWait.SpinUntil(() => engine.Position > TimeSpan.FromSeconds(0.1), TimeSpan.FromSeconds(10)));
        }

        Assert.Equal(0, output.UnderrunFrames);
    }

    /// <summary>The capture output, whose writes can be counted, held up and made to fail.</summary>
    private sealed class WatchedOutput(CaptureAudioOutput capture) : ForwardingOutput(capture)
    {
        private volatile Action? _onWrite;
        private int _writes;
        private int _heldDeck = -1; // all

        public int Writes => Volatile.Read(ref _writes);

        public Action? OnWrite { set => _onWrite = value; }

        /// <summary>A stream has ended before the end of its file.</summary>
        public ManualResetEventSlim BrokeOff { get; } = new();

        public override void MarkEndOfStream(int deck, bool isComplete)
        {
            base.MarkEndOfStream(deck, isComplete);
            if (!isComplete) BrokeOff.Set();
        }

        /// <summary>What <see cref="OnWrite"/> becomes, for that deck, once other frames take the place of what a deck held.</summary>
        public Action? OnWriteAfterFlush { private get; set; }

        public override int Flush(ReadOnlySpan<float> replacement, int deck)
        {
            if (OnWriteAfterFlush is { } onWrite) (_heldDeck, OnWrite) = (deck, onWrite);
            return base.Flush(replacement, deck);
        }

        public override int Write(ReadOnlySpan<float> interleavedFrames, int deck)
        {
            Interlocked.Increment(ref _writes);
            if (_heldDeck < 0 || _heldDeck == deck) _onWrite?.Invoke();
            return base.Write(interleavedFrames, deck);
        }
    }

    [Fact]
    public void The_end_of_a_fade_out_is_reported_once_also_when_another_file_or_place_follows()
    {
        var path = TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 5 * 48000);
        using var capture = new CaptureAudioOutput();
        var output = new WatchedOutput(capture);
        using var engine = new AudioEngine(output, NullLogger<AudioEngine>.Instance);
        var reports = 0;
        engine.FadedOut += (_, _) => Interlocked.Increment(ref reports);
        Assert.Equal(AudioError.None, engine.Open(path).Error);
        Assert.Equal(AudioError.None, engine.Play());
        engine.FadeOut(TimeSpan.Zero);
        Assert.Equal(AudioError.None, engine.Prepare(path).Error);
        capture.Drain(new float[480 * 2]);
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref reports) == 1, TimeSpan.FromSeconds(10)));

        foreach (var follow in new Action[] { () => engine.SwitchToPrepared(), () => engine.Seek(TimeSpan.FromSeconds(1)) })
        {
            follow();
            // The ring is full, so the producer tries to write each time it has looked for what to report.
            var writes = output.Writes;
            Assert.True(SpinWait.SpinUntil(() => output.Writes > writes + 2, TimeSpan.FromSeconds(10)));
            Assert.True(engine.IsFadedOut);
            Assert.Equal(1, Volatile.Read(ref reports));
        }
    }

    [Fact]
    public void A_fade_out_goes_on_and_is_reported_after_the_file_has_failed()
    {
        var path = TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 5 * 48000);
        using var capture = new CaptureAudioOutput();
        var output = new WatchedOutput(capture);
        using var engine = new AudioEngine(output, NullLogger<AudioEngine>.Instance);
        using var failed = new ManualResetEventSlim();
        using var fadedOut = new ManualResetEventSlim();
        engine.Failed += (_, _) => failed.Set();
        engine.FadedOut += (_, _) => fadedOut.Set();
        Assert.Equal(AudioError.None, engine.Open(path).Error);
        Assert.Equal(AudioError.None, engine.Play());
        engine.FadeOut(TimeSpan.FromMilliseconds(500));

        output.OnWrite = () => throw new InvalidOperationException("damaged from here on");
        Assert.True(output.BrokeOff.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));

        Assert.False(fadedOut.IsSet);
        Assert.Equal(24_000, capture.Drain(new float[48_000 * 2]));
        Assert.True(fadedOut.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.False(failed.IsSet); // there is more to hear before that

        Assert.Equal(AudioError.None, engine.Play());
        Assert.Equal(24_000, capture.Drain(new float[48_000 * 2]));
        Assert.True(failed.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void A_file_that_fails_while_the_next_takes_its_place_is_not_reported()
    {
        var path = TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 5 * 48000);
        using var capture = new CaptureAudioOutput();
        var output = new WatchedOutput(capture);
        using var engine = new AudioEngine(output, NullLogger<AudioEngine>.Instance);
        var failures = 0;
        engine.Failed += (_, _) => Interlocked.Increment(ref failures);
        Assert.Equal(AudioError.None, engine.Open(path).Error);
        Assert.Equal(AudioError.None, engine.Prepare(path).Error);
        using var writing = new ManualResetEventSlim();
        output.OnWrite = () =>
        {
            output.OnWrite = null;
            writing.Set();
            Thread.Sleep(200); // the switch below waits for this write
            throw new InvalidOperationException("damaged from here on");
        };
        Assert.True(writing.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));

        engine.SwitchToPrepared();

        Assert.Equal(0, Volatile.Read(ref failures));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void What_was_prepared_plays_before_a_slow_source_has_given_more(bool seek)
    {
        var path = TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 5 * 48000);
        using var capture = new CaptureAudioOutput();
        var output = new WatchedOutput(capture);
        using var engine = new AudioEngine(output, NullLogger<AudioEngine>.Instance);
        using var fadedOut = new ManualResetEventSlim();
        using var more = new ManualResetEventSlim();
        var gaveUp = false;
        engine.FadedOut += (_, _) => fadedOut.Set();
        Assert.Equal(AudioError.None, engine.Open(path).Error);
        Assert.Equal(AudioError.None, engine.Play());
        output.OnWriteAfterFlush = () => gaveUp |= !more.Wait(TimeSpan.FromSeconds(5));
        if (seek) engine.PrepareSeek(TimeSpan.FromSeconds(3));
        else Assert.Equal(AudioError.None, engine.Prepare(path).Error);
        engine.FadeOut(TimeSpan.Zero);
        capture.Drain(new float[480 * 2]);
        Assert.True(fadedOut.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));

        engine.SwitchToPrepared();
        Assert.Equal(AudioError.None, engine.Play());

        Assert.Equal(4800, capture.Drain(new float[48000 * 2])); // what was decoded before: 100 ms
        Assert.False(gaveUp);
        more.Set();
        Assert.True(SpinWait.SpinUntil(() => capture.Drain(new float[480 * 2]) > 0, TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public void A_seek_prepared_while_a_file_plays_leaves_it_playing_until_the_switch()
    {
        var path = TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 5 * 48000);
        using var capture = new CaptureAudioOutput();
        using var engine = new AudioEngine(capture, NullLogger<AudioEngine>.Instance);
        using var fadedOut = new ManualResetEventSlim();
        engine.FadedOut += (_, _) => fadedOut.Set();
        Assert.Equal(AudioError.None, engine.Open(path).Error);
        Assert.Equal(AudioError.None, engine.Play());

        engine.PrepareSeek(TimeSpan.FromSeconds(3));

        Assert.Equal(480, capture.Drain(new float[480 * 2]));
        Assert.Equal(TimeSpan.FromSeconds(0.01), engine.Position);
        engine.FadeOut(TimeSpan.Zero);
        Assert.Equal(240, capture.Drain(new float[480 * 2]));
        Assert.True(fadedOut.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        engine.SwitchToPrepared();
        Assert.Equal(TimeSpan.FromSeconds(3), engine.Position);
        Assert.Equal(2 * 48000 * 2, PlayToEnd(engine, capture).Length);
    }

    [Fact]
    public void A_file_that_cannot_be_prepared_leaves_the_open_one_playing()
    {
        var path = TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 48000);
        using var capture = new CaptureAudioOutput();
        using var engine = new AudioEngine(capture, NullLogger<AudioEngine>.Instance);
        Assert.Throws<InvalidOperationException>(() => engine.Prepare(path));
        Assert.Equal(AudioError.None, engine.Open(path).Error);

        Assert.Equal(AudioError.UnreadableFile, engine.Prepare(Path.Combine(_folder, "missing.wav")).Error);

        Assert.Throws<InvalidOperationException>(() => engine.SwitchToPrepared());
        Assert.Equal(48000 * 2, PlayToEnd(engine, capture).Length);
    }

    [Fact]
    public void A_raw_streams_estimated_length_is_followed_by_its_exact_length_without_delaying_the_open()
    {
        // ADTS AAC carries no length: FFmpeg guesses from the bit rate. Counting the packets is exact
        // but reads the whole file, so it must not hold up the open (500 ms budget, long files).
        var sample = FormatMedia.Create(_folder, ".aac")!;
        using var capture = new CaptureAudioOutput();
        using var engine = new AudioEngine(capture, NullLogger<AudioEngine>.Instance);
        using var changed = new ManualResetEventSlim();
        TimeSpan exact = default;
        engine.DurationChanged += (_, file) => { exact = file.Duration; changed.Set(); };

        var open = engine.Open(sample.Path);

        Assert.Equal(AudioError.None, open.Error);
        Assert.True(open.File!.DurationEstimated);
        Assert.True(changed.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken), "the exact length never arrived");
        Assert.InRange(exact, sample.Reference - TimeSpan.FromMilliseconds(50), sample.Reference + TimeSpan.FromMilliseconds(50));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void No_file_is_open_any_more_once_the_engine_is_closed(bool dispose)
    {
        // Counting a raw stream's length opens the file a second time, on its own thread. Here each of
        // those is held up where it starts, as on a busy computer, also those of the files played before.
        string[] paths = [.. Enumerable.Range(0, 3).Select(i => Path.Combine(_folder, $"{i}.aac"))];
        var sample = FormatMedia.Create(_folder, ".aac")!;
        foreach (var path in paths) File.Copy(sample.Path, path);
        var logger = new CountHoldingLogger(paths);
        using var capture = new CaptureAudioOutput();
        using var engine = new AudioEngine(capture, logger);
        using var closed = new ManualResetEventSlim();
        var closing = new Thread(() => { if (dispose) engine.Dispose(); else engine.Close(); closed.Set(); });
        var lengths = 0;
        engine.DurationChanged += (_, _) => Interlocked.Increment(ref lengths);
        try
        {
            Assert.Equal(AudioError.None, engine.Open(paths[0]).Error);
            foreach (var path in paths[1..])
            {
                Assert.Equal(AudioError.None, engine.Prepare(path).Error);
                engine.SwitchToPrepared(); // does not wait for the counts, or this test would hang here
            }
            logger.WaitUntilAllAreHeld();

            closing.Start();
            foreach (var path in paths.Reverse()) // the oldest file's count last
            {
                Assert.False(closed.Wait(100, TestContext.Current.CancellationToken), $"closed while {Path.GetFileName(path)} could still be opened");
                logger.Release(path);
            }

            Assert.True(closed.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken), "the engine did not close");
            foreach (var path in paths) new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose();
            Assert.Equal(0, lengths);
        }
        finally
        {
            foreach (var path in paths) logger.Release(path);
            if (closing.IsAlive) closing.Join();
        }
    }

    [Fact]
    public void A_file_whose_container_gives_its_length_has_no_estimate_to_correct()
    {
        var path = TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 48000);
        using var capture = new CaptureAudioOutput();
        using var engine = new AudioEngine(capture, NullLogger<AudioEngine>.Instance);
        var changes = 0;
        engine.DurationChanged += (_, _) => Interlocked.Increment(ref changes);

        var open = engine.Open(path);

        Assert.False(open.File!.DurationEstimated);
        Thread.Sleep(100);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void Opens_open_failures_and_device_events_are_logged()
    {
        var path = TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 4800);
        var missing = Path.Combine(_folder, "missing.flac");
        var logger = new ListLogger<AudioEngine>();
        using var capture = new CaptureAudioOutput();
        using var engine = new AudioEngine(capture, logger);
        using var lost = new ManualResetEventSlim();
        engine.Failed += (_, e) => { if (e.Error == AudioError.DeviceLost) lost.Set(); };

        engine.Open(missing);
        engine.Open(path);
        engine.Play();
        capture.SimulateDeviceLost("unplugged");
        Assert.True(lost.Wait(5000, TestContext.Current.CancellationToken));

        var entries = logger.Entries;
        Assert.Contains(entries, e => e.Level == LogLevel.Warning && e.Message.Contains(missing) && e.Message.Contains(nameof(AudioError.UnreadableFile)));
        Assert.Contains(entries, e => e.Level == LogLevel.Information && e.Message.StartsWith("Output opened: 48000 Hz"));
        Assert.Contains(entries, e => e.Level == LogLevel.Information && e.Message.Contains(path) && e.Message.Contains("pcm_s16le"));
        Assert.Contains(entries, e => e.Level == LogLevel.Warning && e.Message.Contains("unplugged"));
    }
}
