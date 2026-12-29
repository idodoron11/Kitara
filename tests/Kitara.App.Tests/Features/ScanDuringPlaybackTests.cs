using Kitara.Audio;
using Kitara.Audio.Tests;
using Kitara.Library;
using Kitara.Playback;
using Kitara.Tags;
using Kitara.Tags.Tests;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests.Features;

/// <summary>
/// Playback is never disturbed by a <b>Scan</b>: the real Player over the null output (a real device
/// thread consuming in real time, counting every frame it had to fill with silence) while the real
/// Library scans a folder of real files.
/// </summary>
public sealed class ScanDuringPlaybackTests : IDisposable
{
    private readonly string _folder = TestMedia.TempFolder();

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task A_track_keeps_playing_without_gaps_while_a_scan_runs()
    {
        var music = Directory.CreateDirectory(Path.Combine(_folder, "music")).FullName;
        var first = TaggedMedia.Mp3(music, "000.mp3", new TestTags(Title: "Song", Artist: "Artist"));
        for (var i = 1; i < 400; i++) File.Copy(first, Path.Combine(music, $"{i:000}.mp3"));
        var track = TestMedia.WriteToneWav(_folder, "playing.wav", 48000, 30 * 48000);
        using var output = new NullAudioOutput();
        using var engine = new AudioEngine(output, NullLogger<AudioEngine>.Instance);
        using var player = new Player(engine, NullLogger<Player>.Instance);
        using var library = SqliteLibrary.Open(Path.Combine(_folder, "library"), new TagReader(), NullLogger<SqliteLibrary>.Instance);
        await player.OpenAsync(track);
        Assert.Equal(PlayerState.Playing, player.Current.State);

        var scan = await library.ScanAsync([music], TestContext.Current.CancellationToken);
        var playingWhenScanEnded = player.Current.State == PlayerState.Playing;
        var underruns = output.UnderrunFrames;

        TestContext.Current.SendDiagnosticMessage($"{scan.Added} tracks scanned during playback; {underruns} underrun frames");
        Assert.Equal(400, scan.Added);
        Assert.True(playingWhenScanEnded, "the scan outlasted the track: it proves nothing");
        Assert.Equal(0, underruns);
    }
}
