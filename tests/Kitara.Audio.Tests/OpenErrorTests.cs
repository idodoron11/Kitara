using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Audio.Tests;

/// <summary>Typed open errors: unsupported, corrupt, unreadable and protected files, and no output device.</summary>
public sealed class OpenErrorTests : IDisposable
{
    private readonly string _folder = TestMedia.TempFolder();
    private readonly CaptureAudioOutput _capture = new();
    private readonly AudioEngine _engine;

    public OpenErrorTests() => _engine = new AudioEngine(_capture, NullLogger<AudioEngine>.Instance);

    public void Dispose()
    {
        _engine.Dispose();
        _capture.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private void AssertFails(AudioError expected, string path)
    {
        var open = _engine.Open(path);
        Assert.Equal(expected, open.Error);
        Assert.Null(open.File);
        Assert.False(string.IsNullOrEmpty(open.Message));
        Assert.Equal(TimeSpan.Zero, _engine.Position);
        Assert.Equal(AudioError.OutputFailed, _engine.Play()); // nothing is open
    }

    [Theory]
    [InlineData("notes.mp3")]
    [InlineData("notes.flac")]
    [InlineData("notes.xyz")]
    public void A_text_file_is_an_unsupported_format(string name) =>
        AssertFails(AudioError.UnsupportedFormat, BadMedia.TextFile(_folder, name));

    [Theory]
    [InlineData("song.mid", "MThd\0\0\0\u0006\0\u0001\0\u0001\u0001àMTrk\0\0\0\u0004\0ÿ/\0")]
    [InlineData("song.dsf", "DSD \u001c\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0fmt 4\0\0\0\0\0\0\0")]
    public void Formats_left_for_later_milestones_are_unsupported(string name, string header)
    {
        // MIDI (milestone 19) and DSD (milestone 19): Kitara's FFmpeg has no demuxer for them yet.
        var path = Path.Combine(_folder, name);
        var bytes = header.Select(c => (byte)c).Concat(new byte[4096]).ToArray();
        File.WriteAllBytes(path, bytes);
        AssertFails(AudioError.UnsupportedFormat, path);
    }

    [Fact]
    public void A_truncated_damaged_file_is_corrupt() =>
        AssertFails(AudioError.CorruptFile, BadMedia.TruncatedDamagedFlac(_folder));

    [Fact]
    public void A_missing_file_is_unreadable() =>
        AssertFails(AudioError.UnreadableFile, Path.Combine(_folder, "missing.flac"));

    [Fact]
    public void An_m4p_is_a_protected_file() =>
        AssertFails(AudioError.ProtectedFile, BadMedia.ProtectedM4p(_folder));

    [Fact]
    public void A_protected_stream_under_another_name_is_a_protected_file() =>
        AssertFails(AudioError.ProtectedFile, BadMedia.ProtectedM4p(_folder, "renamed.m4a"));

    [Fact]
    public void With_no_output_device_the_open_fails_with_no_output_device()
    {
        using var output = new NoDeviceOutput();
        using var engine = new AudioEngine(output, NullLogger<AudioEngine>.Instance);

        var open = engine.Open(TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 4800));

        Assert.Equal(AudioError.NoOutputDevice, open.Error);
        Assert.Equal(TimeSpan.FromSeconds(0.1), open.File?.Duration); // the file itself is fine, and what it is can be shown
    }
}
