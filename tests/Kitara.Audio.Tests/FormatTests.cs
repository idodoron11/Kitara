using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Audio.Tests;

/// <summary>PB-01: every extension of milestone 01 plays through the engine to the capture output.</summary>
public sealed class FormatTests : IDisposable
{
    private static readonly TimeSpan FirstFrameBudget = TimeSpan.FromMilliseconds(500);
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
        using var capture = new CaptureAudioOutput();
        using var engine = new AudioEngine(capture, NullLogger<AudioEngine>.Instance);
        var buffer = new float[1024 * 2];

        var clock = Stopwatch.StartNew();
        var open = engine.Open(sample.Path);
        Assert.Equal(AudioError.None, open.Error);
        Assert.Equal(AudioError.None, engine.Play());
        var first = 0;
        while (first == 0 && clock.Elapsed < TimeSpan.FromSeconds(5)) first = capture.Drain(buffer);
        var firstFrame = clock.Elapsed;

        var rest = AudioEngineTests.PlayToEnd(engine, capture);
        var decoded = TimeSpan.FromSeconds((first + rest.Length / 2) / (double)engine.OutputFormat.SampleRate);
        TestContext.Current.SendDiagnosticMessage(
            $"{extension} ({open.File!.Codec}, {sample.Origin}): first frame {firstFrame.TotalMilliseconds:F1} ms, " +
            $"duration {open.File.Duration.TotalMilliseconds:F1} ms, decoded {decoded.TotalMilliseconds:F1} ms, reference {sample.Reference.TotalMilliseconds} ms");

        Assert.True(first > 0, "no frame reached the output");
        Assert.True(firstFrame <= FirstFrameBudget, $"the first frame took {firstFrame.TotalMilliseconds:F1} ms");
        Assert.InRange(open.File.Duration, sample.Reference - DurationTolerance, sample.Reference + DurationTolerance);
        Assert.InRange(decoded, sample.Reference - DurationTolerance, sample.Reference + DurationTolerance);
    }

    [Fact]
    public void Every_extension_the_app_offers_has_a_sample()
    {
        // The dialog filter and drops use SupportedFiles; .m4p is there only to report it as protected.
        var offered = SupportedFiles.Extensions.Where(e => e != ".m4p").Order();
        Assert.Equal(FormatMedia.Extensions.Order(), offered);
    }
}
