using Kitara.Audio;
using Kitara.Audio.Tests;
using Kitara.Tags.Tests;

namespace Kitara.Playback.Tests;

/// <summary>A lost device leaves <b>Now Playing</b> as it is: the same <b>Entry</b>, with the same ones to come.</summary>
public sealed class NowPlayingLossTests : NowPlayingTestBase
{
    private const int Rate = 48000;

    private static readonly CaptureDevice Speakers = new(new AudioDevice("1", "Speakers"), Rate);
    private static readonly CaptureDevice Headphones = new(new AudioDevice("2", "Headphones"), Rate);

    private readonly NowPlaying _nowPlaying;
    private readonly NowPlayingRecorder _recorder;

    public NowPlayingLossTests()
    {
        _capture.Devices = [Speakers, Headphones];
        _nowPlaying = Start(1);
        _nowPlaying.SetOutputDevice(Headphones.Device);
        _recorder = new NowPlayingRecorder(_nowPlaying);
    }

    public override void Dispose()
    {
        _recorder.Dispose();
        _nowPlaying.Dispose();
        base.Dispose();
    }

    /// <summary>Plays the first of three Tracks of 3 s for a second, and unplugs the headphones.</summary>
    private async Task LoseAsync()
    {
        foreach (var title in "ABC") TaggedMedia.Mp3(_music, title + ".mp3", new TestTags(Title: title.ToString(), Artist: "Artist", Album: "Album"));
        await ScanAsync();
        await _nowPlaying.PlayNowAsync([.. "ABC".Select(title => _tracks[title.ToString()])], 0);
        PlayFor(_nowPlaying, 1, "a second has played");

        _capture.SimulateUnplugged(Headphones);
        _recorder.WaitFor(now => now is { State: PlayerState.Paused, OutputLoss.Device: "Headphones" });
        _nowPlaying.Settle(_player);
    }

    private static string? NameOf(Entry? entry) => Path.GetFileNameWithoutExtension(entry?.Path);

    [Fact]
    public async Task The_same_entry_is_paused_and_play_goes_on_with_it_and_then_the_next()
    {
        await LoseAsync();
        var now = _nowPlaying.Current;
        Assert.Equal((PlayerState.Paused, "A", "B", 3), (now.State, NameOf(now.Playing?.Entry), NameOf(now.Next), now.Entries.Count));
        Assert.Equal((null, null), (now.LastError, now.PassedOver));
        Assert.Equal(1, now.Position.TotalSeconds, 1.0 / Rate);

        _nowPlaying.Play();
        _recorder.WaitFor(playing => playing is { State: PlayerState.Playing, OutputLoss: null, MissingDevice: "Headphones" });
        _nowPlaying.Settle(_player);
        Assert.Equal((now.Playing!.Entry.Id, 0), (_nowPlaying.Current.Playing!.Entry.Id, _player.Current.JoinCount));
        Assert.InRange(_nowPlaying.Current.Position.TotalSeconds, 0.999, 1.5); // it goes on with that play of it

        // Not until B is announced: by then all three could be over.
        PlayFor(_nowPlaying, 3, "the rest of A and a second of B have played");
        Assert.True((NameOf(_nowPlaying.Current.Playing?.Entry), _player.Current.JoinCount) == ("B", 1), Describe(_nowPlaying));
        Assert.All(_recorder.Seen, seen => Assert.Null(seen.Snapshot.PassedOver));
    }

    [Fact]
    public async Task The_list_and_the_entry_can_be_changed_while_it_is_paused()
    {
        await LoseAsync();
        await _nowPlaying.QueueNextAsync([_tracks["C"]]).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal("C", NameOf(_nowPlaying.Current.Next));

        _nowPlaying.Next();

        _recorder.WaitFor(now => NameOf(now.Playing?.Entry) == "C" && now is { State: PlayerState.Playing, MissingDevice: "Headphones", OutputLoss: null });
        _capture.PlayOut(() => _capture.Drain(new float[480 * 2]) > 0, "it is heard", () => Describe(_nowPlaying));
    }
    [Fact]
    public async Task Another_device_starts_nothing_after_the_end_and_a_skip_that_found_nothing()
    {
        await LoseAsync();
        _nowPlaying.Play(); // which opens the file once more
        _recorder.WaitFor(now => now.State == PlayerState.Playing);
        _nowPlaying.SetRepeat(RepeatMode.One);
        _nowPlaying.SetStopAfter(_nowPlaying.Current.Playing!.Entry.Id);
        PlayOut(_nowPlaying, () => _nowPlaying.Current.State == PlayerState.Stopped, "it has ended");
        foreach (var title in "BC") File.Delete(Path.Combine(_music, title + ".mp3"));
        _nowPlaying.Next();
        _nowPlaying.Settle(_player);

        _nowPlaying.SetOutputDevice(Speakers.Device);

        _nowPlaying.Settle(_player);
        _nowPlaying.Settle(_player);
        Assert.Equal((PlayerState.Stopped, "A"), (_nowPlaying.Current.State, NameOf(_nowPlaying.Current.Playing?.Entry)));
        Assert.Equal(PlayerState.Stopped, _player.Current.State);
    }
}
