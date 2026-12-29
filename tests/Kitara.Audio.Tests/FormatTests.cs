using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Audio.Tests;

/// <summary>Every extension of milestone 01 plays through the engine to the capture output.</summary>
public sealed class FormatTests : IDisposable
{
    private static readonly TimeSpan FirstFrameBudget = TimeSpan.FromMilliseconds(500);
    private const int FirstFrameAttempts = 5;
    private static readonly TimeSpan DurationTolerance = TimeSpan.FromMilliseconds(50);

    private readonly string _folder = TestMedia.TempFolder();

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    public static TheoryData<string> Extensions => [.. FormatMedia.Extensions];

    static FormatTests()
    {
        // Load FFmpeg and JIT the engine once, as the running app has by the time the owner opens
        // a file, so the 500 ms budget measures opening a file, not starting the process.
        var folder = TestMedia.TempFolder();
        using (var capture = new CaptureAudioOutput())
        using (var engine = new AudioEngine(capture, NullLogger<AudioEngine>.Instance))
        {
            engine.Open(TestMedia.WriteToneWav(folder, "warm.wav", 48000, 4800));
            engine.Play();
            capture.Drain(new float[4800 * 2]);
        }
        Directory.Delete(folder, recursive: true);
    }

    [Theory]
    [MemberData(nameof(Extensions))]
    public void Plays_within_500_ms_of_open_and_its_duration_matches_the_reference(string extension)
    {
        var sample = FormatMedia.Create(_folder, extension);
        if (sample is null) Assert.Skip($"no committed {extension} sample yet (see Media/Committed/ORIGIN.txt)");
        // A run over the budget is opened again with a fresh engine, up to FirstFrameAttempts times.
        // On a shared CI runner the first cases run while every test process starts at once, and the
        // scheduler, not the engine, cost them 0.7-1.3 s (win-x64, December 2026; 2-75 ms otherwise).
        // A slow engine misses every attempt; the diagnostic lists them all.
        var attempts = new List<double>();
        FirstFrame run;
        while (true)
        {
            run = new FirstFrame(sample.Path);
            attempts.Add(run.Elapsed.TotalMilliseconds);
            if (run.Elapsed <= FirstFrameBudget || attempts.Count == FirstFrameAttempts) break;
            run.Dispose();
        }
        using var played = run;
        var (capture, engine, open, first, firstFrame) = (run.Capture, run.Engine, run.Open, run.Frames, run.Elapsed);
        var tries = string.Join(", ", attempts.Select(ms => $"{ms:F1}"));

        var rest = AudioEngineTests.PlayToEnd(engine, capture);
        var decoded = TimeSpan.FromSeconds((first + rest.Length / 2) / (double)capture.Format.SampleRate);
        // A bit-rate estimate is followed by the exact length (counted after the open).
        var duration = open.File!.Duration;
        if (open.File.DurationEstimated)
        {
            Assert.True(run.ExactKnown.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken), "the exact length never arrived");
            duration = run.Exact;
        }
        TestContext.Current.SendDiagnosticMessage(
            $"{extension} ({open.File.Codec}, {sample.Origin}): first frame {tries} ms, " +
            $"duration {duration.TotalMilliseconds:F1} ms{(open.File.DurationEstimated ? $" (estimate {open.File.Duration.TotalMilliseconds:F1} ms)" : "")}, " +
            $"decoded {decoded.TotalMilliseconds:F1} ms, reference {sample.Reference.TotalMilliseconds} ms");

        Assert.True(first > 0, "no frame reached the output");
        Assert.True(firstFrame <= FirstFrameBudget, $"the first frame took {tries} ms in {attempts.Count} attempts");
        Assert.InRange(duration, sample.Reference - DurationTolerance, sample.Reference + DurationTolerance);
        Assert.InRange(decoded, sample.Reference - DurationTolerance, sample.Reference + DurationTolerance);
    }

    [Theory]
    [MemberData(nameof(Extensions))]
    public void A_seek_lands_where_an_unbroken_decode_has_that_position(string extension)
    {
        var sample = FormatMedia.Create(_folder, extension, sweep: true);
        if (sample is null) Assert.Skip($"no committed {extension} sample yet (see Media/Committed/ORIGIN.txt)");
        var target = TimeSpan.FromSeconds(1.5);
        float[] unbroken, seeked;
        int rate;
        using (var capture = new CaptureAudioOutput())
        using (var engine = new AudioEngine(capture, NullLogger<AudioEngine>.Instance))
        {
            Assert.Equal(AudioError.None, engine.Open(sample.Path).Error);
            unbroken = AudioEngineTests.PlayToEnd(engine, capture);
            rate = capture.Format.SampleRate;
        }
        using (var capture = new CaptureAudioOutput())
        using (var engine = new AudioEngine(capture, NullLogger<AudioEngine>.Instance))
        {
            Assert.Equal(AudioError.None, engine.Open(sample.Path).Error);
            engine.Seek(target);
            seeked = AudioEngineTests.PlayToEnd(engine, capture);
        }

        // Where in the unbroken decode the seeked audio best matches (left channel, 4096 frames,
        // skipping the first 1024 seeked frames, where a lossy decoder is still warming up). Lags are
        // tried nearest first, and a farther one wins only if it matches clearly better. A match already
        // within rounding noise ends the search: the tone repeats exactly every 50 ms (2400 frames at
        // 48 kHz) and soxr leaves ~1e-16 residue at its exact zero crossings, so for a lossless sample the
        // ±50 ms aliases score as near zero as lag 0, and which is lower differs by OS (TAK/APE, linux-x64).
        const int skip = 1024, window = 4096, search = 2400; // ±50 ms at 48 kHz
        const double noise = 1e-9; // mean |diff|; one 24-bit step is 1.2e-7
        var expected = (int)(target.TotalSeconds * rate) + skip;
        double Error(int lag)
        {
            double error = 0;
            for (var i = 0; i < window; i++) error += Math.Abs(seeked[(skip + i) * 2] - unbroken[(expected + lag + i) * 2]);
            return error / window;
        }
        int bestLag = 0;
        var bestError = Error(0);
        for (var d = 1; d <= search && bestError > noise; d++)
            foreach (var lag in (int[])[-d, d])
            {
                var error = Error(lag);
                if (error < bestError * 0.5) (bestError, bestLag) = (error, lag);
            }
        var exact = seeked.AsSpan(skip * 2, window * 2).SequenceEqual(unbroken.AsSpan(expected * 2, window * 2));
        var offMs = bestLag * 1000.0 / rate;
        TestContext.Current.SendDiagnosticMessage(
            $"{extension} ({sample.Origin}): seek to {target.TotalSeconds} s lands {offMs:F2} ms off (mean |diff| {bestError:E2}), sample-exact {exact}" +
            (sample.Aperiodic ? "" : " (periodic tone: offsets only show modulo 4.5 ms)"));
        var tolerance = SeekToleranceMs.GetValueOrDefault(extension, 1.0);
        Assert.InRange(offMs, -tolerance, tolerance);
    }

    // Measured 2026-12-08 (win-x64, k2): every other sample lands within 1 ms, most sample-exact.
    // These containers place packets only to the millisecond, and FFmpeg's decoders cannot correct
    // it: Matroska (Vorbis) lands 9.3 ms late, ASF (WMA) 13.9 ms early. Speex is the committed
    // periodic tone, so a lossy decoder's warm-up makes its offset unmeasurable (-1.8 ms seen).
    private static readonly Dictionary<string, double> SeekToleranceMs = new()
    {
        [".spx"] = 5,
    };

    /// <summary>Their files give times that are only right to the millisecond.</summary>
    private static readonly string[] Inexact = [".mka", ".webm", ".wma"];

    [Theory]
    [MemberData(nameof(Extensions))]
    public void Each_sample_after_a_seek_is_that_of_an_unbroken_decode(string extension)
    {
        // At the file's own rate, so no resampler stands between; also near the end, and from the first sample on, where a lossy
        // decoder would still warm up. In the first 0.2 s it can: some of what an encoder put before the sound has no place to be found at.
        var sample = FormatMedia.Create(_folder, extension, sweep: true);
        if (sample is null) Assert.Skip($"no committed {extension} sample yet (see Media/Committed/ORIGIN.txt)");
        using var capture = new CaptureAudioOutput();
        var output = new AtFileRate(capture);
        using var engine = new AudioEngine(output, NullLogger<AudioEngine>.Instance);
        string? failure = null;
        engine.Failed += (_, e) => failure = e.Message;
        output.Rate = engine.Open(sample.Path).File!.SampleRate;
        engine.Open(sample.Path);
        var unbroken = AudioEngineTests.PlayToEnd(engine, capture);

        // Opus in WebM starts to decode less far before the place than in Ogg, and what it gives first is then within -50 dB.
        var (tolerance, limit) = Inexact.Contains(extension) ? (output.Rate / 1000, 3e-3) : (0, 1e-4);

        for (var at = 9500; at < unbroken.Length / 2; at += 9001)
        {
            engine.Open(sample.Path);
            engine.Seek(new TimeSpan((((long)at * TimeSpan.TicksPerSecond) + output.Rate - 1) / output.Rate));
            Assert.Null(failure);
            var seeked = AudioEngineTests.PlayToEnd(engine, capture);

            var from = (unbroken.Length - seeked.Length) / 2; // both end with the file
            Assert.InRange(from, at - tolerance, at + tolerance);
            for (var i = 0; i < seeked.Length; i++)
                if (Math.Abs(unbroken[(from * 2) + i] - seeked[i]) > limit) Assert.Fail($"after a seek to frame {at}, frame {i / 2} is {seeked[i]} and not {unbroken[(from * 2) + i]}");
        }
    }

    /// <summary>A capture output at the rate of the file.</summary>
    private sealed class AtFileRate(CaptureAudioOutput capture) : ForwardingOutput(capture)
    {
        public int Rate { get; set; }

        public override AudioOutputResult Open(AudioFormat format, AudioDevice? device) => base.Open(format with { SampleRate = Rate }, device);
    }

    /// <summary>Opens a file in a fresh engine, plays it, and times the first frame reaching the output.</summary>
    private sealed class FirstFrame : IDisposable
    {
        public FirstFrame(string path)
        {
            Capture = new CaptureAudioOutput();
            Engine = new AudioEngine(Capture, NullLogger<AudioEngine>.Instance);
            Engine.DurationChanged += (_, file) => { Exact = file.Duration; ExactKnown.Set(); };
            var buffer = new float[1024 * 2];
            var clock = Stopwatch.StartNew();
            Open = Engine.Open(path);
            Assert.Equal(AudioError.None, Open.Error);
            Assert.Equal(AudioError.None, Engine.Play());
            while (Frames == 0 && clock.Elapsed < TimeSpan.FromSeconds(5)) Frames = Capture.Drain(buffer);
            Elapsed = clock.Elapsed;
        }

        public CaptureAudioOutput Capture { get; }
        public AudioEngine Engine { get; }
        public AudioOpenResult Open { get; }
        public int Frames { get; }
        public TimeSpan Elapsed { get; }
        public ManualResetEventSlim ExactKnown { get; } = new();
        public TimeSpan Exact { get; private set; }

        public void Dispose()
        {
            Engine.Dispose();
            Capture.Dispose();
            ExactKnown.Dispose();
        }
    }

    [Fact]
    public void Every_extension_the_app_offers_has_a_sample()
    {
        // The dialog filter and drops use SupportedFiles; .m4p is there only to report it as protected.
        var offered = SupportedFiles.Extensions.Where(e => e != ".m4p").Order();
        Assert.Equal(FormatMedia.Extensions.Order(), offered);
    }
}
