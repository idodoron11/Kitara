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
        var track = TestMedia.WriteToneWav(_folder, "playing.wav", 48000, 3 * 48000);
        using var output = new NullAudioOutput();
        using var engine = new AudioEngine(output, NullLogger<AudioEngine>.Instance);
        using var player = new Player(engine, NullLogger<Player>.Instance);
        using var library = SqliteLibrary.Open(Path.Combine(_folder, "library"), new TagReader(), NullLogger<SqliteLibrary>.Instance);
        using var ended = new ManualResetEventSlim();
        player.Changed += (_, snapshot) => { if (snapshot.State == PlayerState.Stopped) ended.Set(); };
        await player.OpenAsync(track);
        Assert.Equal(PlayerState.Playing, player.Current.State);

        var scan = await library.ScanAsync([music], TestContext.Current.CancellationToken);
        var playingWhenScanEnded = player.Current.State == PlayerState.Playing;
        var finished = ended.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);

        TestContext.Current.SendDiagnosticMessage($"{scan.Added} tracks scanned during playback; {output.UnderrunFrames} underrun frames");
        Assert.Equal(400, scan.Added);
        Assert.True(playingWhenScanEnded, "the scan outlasted the track: it proves nothing");
        Assert.True(finished, "the track did not end");
        Assert.Equal(0, output.UnderrunFrames);
    }
}
