namespace Kitara.Audio.Tests;

/// <summary>
/// The probe gives a file's audio properties without decoding (for files TagLib# cannot open),
/// or the same typed errors as opening the file to play.
/// </summary>
public sealed class AudioProbeTests : IDisposable
{
    private static readonly TimeSpan DurationTolerance = TimeSpan.FromMilliseconds(50);

    /// <summary>
    /// The bit depth of each lossless sample: 16 (the tone), but 8 for WavPack and TTA, whose FFmpeg
    /// encoders take unsigned 8-bit samples first and so get them from EncodedMedia. Lossy: 0.
    /// </summary>
    private static readonly Dictionary<string, int> LosslessBitDepth = new(StringComparer.Ordinal)
    {
        [".flac"] = 16, [".oga"] = 16, [".wav"] = 16, [".bwf"] = 16, [".aif"] = 16, [".aiff"] = 16,
        [".tak"] = 16, [".ape"] = 16, [".wv"] = 8, [".tta"] = 8,
    };

    private readonly string _folder = TestMedia.TempFolder();

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    public static TheoryData<string> Extensions => [.. FormatMedia.Extensions];

    [Theory]
    [MemberData(nameof(Extensions))]
    public void Gives_the_properties_of_every_playable_format(string extension)
    {
        var sample = FormatMedia.Create(_folder, extension);
        if (sample is null) Assert.Skip($"no committed {extension} sample yet (see Media/Committed/ORIGIN.txt)");

        var probe = AudioProbe.Probe(sample.Path);

        Assert.Equal(AudioError.None, probe.Error);
        var info = Assert.IsType<AudioProbeInfo>(probe.Info);
        TestContext.Current.SendDiagnosticMessage(
            $"{extension}: {info.Codec}, {info.SampleRate} Hz, {info.Channels} ch, {info.BitDepth} bit, {info.Bitrate} kbit/s, {info.Duration.TotalMilliseconds:F1} ms");
        Assert.False(string.IsNullOrEmpty(info.Codec));
        Assert.Contains(info.SampleRate, new[] { 32000, 44100, 48000 });
        Assert.Equal(2, info.Channels);
        Assert.InRange(info.Duration, sample.Reference - DurationTolerance, sample.Reference + DurationTolerance);
        Assert.True(info.Bitrate > 0, $"bit rate {info.Bitrate}");
        Assert.Equal(LosslessBitDepth.GetValueOrDefault(extension), info.BitDepth);
    }

    [Fact]
    public void Gives_the_exact_rate_and_bit_depth_of_a_wav()
    {
        var path = TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 48000);

        var info = AudioProbe.Probe(path).Info!;

        Assert.Equal("pcm_s16le", info.Codec);
        Assert.Equal(48000, info.SampleRate);
        Assert.Equal(16, info.BitDepth);
        Assert.Equal(48000 * 2 * 16 / 1000, info.Bitrate);
        Assert.Equal(TimeSpan.FromSeconds(1), info.Duration);
    }

    [Fact]
    public void A_text_file_is_an_unsupported_format() =>
        AssertFails(AudioError.UnsupportedFormat, BadMedia.TextFile(_folder, "notes.mp3"));

    [Fact]
    public void A_file_cut_inside_its_header_is_corrupt()
    {
        // The probe reads headers only: damage in the audio data is found when playing, not here.
        var path = BadMedia.TruncatedDamagedFlac(_folder);
        var bytes = File.ReadAllBytes(path);
        File.WriteAllBytes(path, bytes[..200]);

        AssertFails(AudioError.CorruptFile, path);
    }

    [Fact]
    public void A_missing_file_is_unreadable() =>
        AssertFails(AudioError.UnreadableFile, Path.Combine(_folder, "missing.flac"));

    [Fact]
    public void An_m4p_is_a_protected_file() =>
        AssertFails(AudioError.ProtectedFile, BadMedia.ProtectedM4p(_folder));

    private static void AssertFails(AudioError expected, string path)
    {
        var probe = AudioProbe.Probe(path);

        Assert.Equal(expected, probe.Error);
        Assert.Null(probe.Info);
        Assert.False(string.IsNullOrEmpty(probe.Message));
    }
}
