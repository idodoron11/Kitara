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
        Assert.Equal(48000, engine.OutputFormat.SampleRate);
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
        Assert.Equal(48000, engine.OutputFormat.SampleRate);
        var frames = PlayToEnd(engine, capture);
        // Two seconds at 48 kHz, give or take the resampler's edges (well under a millisecond).
        Assert.InRange(frames.Length / 2, 96_000 - 48, 96_000 + 48);
        // Still the 440 Hz tone on the left: count rising zero crossings over the middle second.
        var crossings = 0;
        for (var i = 48_000; i < 96_000 - 1 && i + 1 < frames.Length / 2; i++)
            if (frames[i * 2] < 0 && frames[(i + 1) * 2] >= 0) crossings++;
        Assert.InRange(crossings, 439, 441);
    }

    [Fact]
    public void Forced_gen2_garbage_collections_during_playback_cause_no_underruns()
    {
        // The null backend consumes in real time, as a device does; capture cannot underrun.
        var path = TestMedia.WriteToneWav(_folder, "tone-3s.wav", 48000, 3 * 48000);
        using var output = new NullAudioOutput();
        using var engine = new AudioEngine(output, NullLogger<AudioEngine>.Instance);
        using var ended = new ManualResetEventSlim();
        engine.Ended += (_, _) => ended.Set();
        Assert.Equal(AudioError.None, engine.Open(path).Error);

        var gen2Before = GC.CollectionCount(2);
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
        stress.Start();
        Assert.Equal(AudioError.None, engine.Play());

        var finished = ended.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        stop.Cancel();
        stress.Join();

        var gen2 = GC.CollectionCount(2) - gen2Before;
        TestContext.Current.SendDiagnosticMessage($"{gen2} forced gen-2 collections during 3 s of playback; {output.UnderrunFrames} underrun frames");
        Assert.True(finished, "the file did not end");
        Assert.Equal(0, output.UnderrunFrames);
        Assert.True(gen2 >= 20, $"only {gen2} gen-2 collections ran: too few to prove anything");
        Assert.Equal(TimeSpan.FromSeconds(3), engine.Position);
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
