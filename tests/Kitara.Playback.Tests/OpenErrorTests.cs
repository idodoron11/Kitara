using Kitara.Audio;
using Kitara.Audio.Tests;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Playback.Tests;

/// <summary>Files and devices that cannot play leave the player stopped with the typed error, never throwing.</summary>
public sealed class OpenErrorTests : IDisposable
{
    private readonly string _folder = TestMedia.TempFolder();

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static async Task<PlayerSnapshot> OpenWith(IAudioOutput output, string path)
    {
        using var engine = new AudioEngine(output, NullLogger<AudioEngine>.Instance);
        using var player = new Player(engine, NullLogger<Player>.Instance);
        using var recorder = new SnapshotRecorder(player);

        await player.OpenAsync(path); // completes; never throws

        return recorder.WaitFor(s => s.LastError is not null);
    }

    [Theory]
    [InlineData("damaged", AudioError.CorruptFile)]
    [InlineData("protected", AudioError.ProtectedFile)]
    [InlineData("text", AudioError.UnsupportedFormat)]
    public async Task A_bad_file_leaves_the_player_stopped_with_its_error(string kind, AudioError expected)
    {
        var path = kind switch
        {
            "damaged" => BadMedia.TruncatedDamagedFlac(_folder),
            "protected" => BadMedia.ProtectedM4p(_folder),
            _ => BadMedia.TextFile(_folder, "notes.mp3"),
        };
        using var capture = new CaptureAudioOutput();

        var snapshot = await OpenWith(capture, path);

        Assert.Equal(PlayerState.Stopped, snapshot.State);
        Assert.Equal(expected, snapshot.LastError!.Error);
        Assert.Equal(path, snapshot.LastError.Path);
        Assert.Equal(0, capture.Drain(new float[1024]));
    }

    [Fact]
    public async Task No_output_device_leaves_the_player_stopped_with_that_error()
    {
        using var output = new NoDeviceOutput();

        var snapshot = await OpenWith(output, TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 4800));

        Assert.Equal(PlayerState.Stopped, snapshot.State);
        Assert.Equal(AudioError.NoOutputDevice, snapshot.LastError!.Error);
    }
}
