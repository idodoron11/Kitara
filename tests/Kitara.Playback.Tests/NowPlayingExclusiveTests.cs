using Kitara.Audio;
using Kitara.Audio.Tests;
using Kitara.Library;
using Kitara.Settings.Tests;
using Kitara.Tags.Tests;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Playback.Tests;

/// <summary>
/// The <b>Now Playing list</b> on a device that is open exclusively: Tracks of several rates, each at a level of its own that says in the
/// samples a device gets which one it is, and how much of it was heard.
/// </summary>
public sealed class NowPlayingExclusiveTests : LibraryTestBase
{
    private const int Cd = 44100, High = 96000;

    private readonly CaptureAudioOutput _capture = new();
    private readonly CaptureDevice _dac;
    private readonly ListenedOutput _output;
    private readonly AudioEngine _engine;
    private readonly BreakingEngine _breaking;
    private readonly FakeTime _time = new();
    private readonly Player _player;
    private readonly NowPlaying _nowPlaying;
    private readonly NowPlayingRecorder _recorder;
    private readonly List<(char Title, int Frames)> _runs = []; // of what was heard in full, in order

    public NowPlayingExclusiveTests()
    {
        _dac = new CaptureDevice(new AudioDevice("2", "Dac"), 48000) { ExclusiveRates = [Cd, 48000, High] };
        _capture.Devices = [new CaptureDevice(new AudioDevice("1", "Speakers"), 48000), _dac];
        _output = new ListenedOutput(_capture);
        _engine = new AudioEngine(_output, NullLogger<AudioEngine>.Instance);
        _breaking = new BreakingEngine(_engine);
        _player = new Player(_breaking, NullLogger<Player>.Instance, _time);
        _nowPlaying = new NowPlaying(_player, _library, NullLogger<NowPlaying>.Instance, new Random(2));
        _nowPlaying.SetOutputDevice(_dac.Device, isExclusive: true);
        _recorder = new NowPlayingRecorder(_nowPlaying);
    }

    public override void Dispose()
    {
        _recorder.Dispose();
        _nowPlaying.Dispose();
        _player.Dispose();
        _engine.Dispose();
        _capture.Dispose();
        base.Dispose();
    }

    // ------------------------------------------------------------------ Tracks and listening

    private static int LevelOf(char title) => (title - 'A' + 1) * 2000;

    /// <summary>Adds Tracks to the Library, each of a second unless told otherwise.</summary>
    private async Task<TrackId[]> AddAsync(params (char Title, int Rate, double Seconds)[] tracks)
    {
        foreach (var (title, rate, seconds) in tracks)
        {
            var level = (short)LevelOf(title);
            TaggedMedia.Edit(TestMedia.WriteWav(_music, title + ".wav", rate, (int)(rate * seconds), _ => (level, level)), file =>
            {
                file.Tag.Title = title.ToString();
                file.Tag.Performers = ["Artist"];
            });
        }

        await ScanAsync();
        return [.. tracks.Select(track => _tracks[track.Title.ToString()])];
    }

    private int Hear(int frames = 480)
    {
        var buffer = new int[frames * 2];
        var got = _capture.Drain(buffer);
        for (var i = 0; i < got; i++)
        {
            var title = (char)('A' + (buffer[i * 2] / (2000 << 16)) - 1);
            if (buffer[i * 2] == 0 || buffer[i * 2] != LevelOf(title) << 16) continue; // silent, or in a fade
            if (_runs.Count == 0 || _runs[^1].Title != title) _runs.Add((title, 0));
            _runs[^1] = (title, _runs[^1].Frames + 1);
        }

        return got;
    }

    private void HearUntil(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"timed out waiting until {what}; heard {string.Join(", ", _runs)}; {_player.Current}");
            if (Hear() == 0) Thread.Sleep(1);
        }
    }

    private void HearUntilStopped() => HearUntil(() => !_nowPlaying.Current.IsPlayingOrPaused, "it has stopped");

    private void HearUntilPlaying(char title, int frames = 1) =>
        HearUntil(() => TitleOf(_nowPlaying.Current) == title && _runs.Count > 0 && _runs[^1].Title == title && _runs[^1].Frames >= frames, $"{title} is heard");

    private static char? TitleOf(NowPlayingSnapshot now) => Path.GetFileNameWithoutExtension(now.Playing?.Entry.Path)?[0];

    private void AssertNoFailure() => Assert.All(_recorder.Seen, seen => Assert.Equal((null, null), (seen.Snapshot.LastError, seen.Snapshot.PassedOver)));

    // ------------------------------------------------------------------ from one Track to the next

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // which is left out between two rates
    public async Task Tracks_of_several_rates_play_in_full_and_in_order(bool crossfades)
    {
        if (crossfades) _nowPlaying.SetCrossfade(new CrossfadeSettings(TimeSpan.FromSeconds(1), TimeSpan.Zero, ExceptAlbums: false, WhenSkipping: true));
        await _nowPlaying.PlayNowAsync(await AddAsync(('A', Cd, 2), ('B', High, 2), ('C', 48000, 2)), 0);

        HearUntilStopped();

        Assert.Equal([('A', 2 * Cd), ('B', 2 * High), ('C', 2 * 48000)], _runs);
        AssertNoFailure();
    }

    [Fact]
    public async Task What_is_queued_late_plays_next_and_a_stop_after_current_stops()
    {
        var tracks = await AddAsync(('A', Cd, 3), ('B', High, 1), ('C', 48000, 3));
        await _nowPlaying.PlayNowAsync([tracks[0], tracks[1]], 0);
        HearUntilPlaying('A', 2 * Cd);

        await _nowPlaying.QueueNextAsync([tracks[2]]);
        _nowPlaying.SetStopAfter(_nowPlaying.Current.Next!.Id);
        _nowPlaying.Settle(_player);
        HearUntilStopped();

        Assert.Equal([('A', 3 * Cd), ('C', 3 * 48000)], _runs);
        AssertNoFailure();
    }

    [Fact]
    public async Task The_list_repeats_across_rates()
    {
        _nowPlaying.SetRepeat(RepeatMode.All);
        await _nowPlaying.PlayNowAsync(await AddAsync(('A', Cd, 1), ('B', High, 1)), 0);

        HearUntil(() => _runs.Count == 4, "it has gone round");

        Assert.Equal([('A', Cd), ('B', High), ('A', Cd)], _runs.Take(3));
        AssertNoFailure();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_skip_to_another_rate_plays_that_track_from_its_first_sample(bool crossfades)
    {
        if (crossfades) _nowPlaying.SetCrossfade(new CrossfadeSettings(TimeSpan.FromSeconds(1), TimeSpan.Zero, ExceptAlbums: false, WhenSkipping: true));
        await _nowPlaying.PlayNowAsync(await AddAsync(('A', Cd, 5), ('B', High, 1), ('C', High, 1)), 0);
        HearUntilPlaying('A', Cd);

        _nowPlaying.Next();
        _nowPlaying.SetCrossfade(null); // the skip was asked for before
        _nowPlaying.Settle(_player);
        HearUntilStopped();

        Assert.Equal([('B', High), ('C', High)], _runs.Skip(1)); // these two join
        AssertNoFailure();
    }

    [Fact]
    public async Task A_seek_asked_for_with_the_skip_is_done_at_the_new_rate()
    {
        await _nowPlaying.PlayNowAsync(await AddAsync(('A', Cd, 5), ('B', High, 3)), 0);
        HearUntilPlaying('A', Cd);

        _nowPlaying.Next();
        _nowPlaying.Seek(TimeSpan.FromSeconds(2));
        _nowPlaying.Settle(_player);
        HearUntilStopped();

        Assert.InRange(_runs[^1].Frames, High / 2, High); // but for the fade in
        Assert.Equal('B', _runs[^1].Title);
        AssertNoFailure();
    }

    [Fact]
    public async Task Paused_at_the_end_the_file_of_another_rate_waits_until_play()
    {
        await AddAsync(('A', Cd, 1), ('B', High, 1));
        using var output = new CaptureAudioOutput { Devices = [_dac] };
        using var engine = new AudioEngine(output, NullLogger<AudioEngine>.Instance);
        using var player = new Player(engine, NullLogger<Player>.Instance, _time);
        void TakeUntil(Func<bool> condition, string what)
        {
            var deadline = DateTime.UtcNow.AddSeconds(20);
            while (!condition())
            {
                Assert.True(DateTime.UtcNow < deadline, $"timed out waiting until {what}; {player.Current}");
                if (output.Drain(new int[960]) == 0) Thread.Sleep(1);
            }
        }

        player.SetOutputDevice(_dac.Device, isExclusive: true);
        await player.OpenAsync(Path.Combine(_music, "A.wav"));
        Assert.Null(await player.PrepareNextAsync(Path.Combine(_music, "B.wav")));
        TakeUntil(() => engine.Position.TotalSeconds > 0.95, "it is near its end");
        player.Pause(); // the fade is longer than what is left
        await player.HoldNextAsync(); // it fades by now
        TakeUntil(() => engine.HasEnded && engine.IsFadedOut, "it is over");
        await player.HoldNextAsync();
        player.LetNextStart();
        await player.HoldNextAsync();
        player.LetNextStart();
        Assert.Equal((PlayerState.Paused, "A.wav", Cd), (player.Current.State, Path.GetFileName(player.Current.Path), output.Format.SampleRate));

        player.Play();

        TakeUntil(() => player.Current is { State: PlayerState.Playing, JoinCount: 1 }, "the next plays");
        Assert.Equal(("B.wav", High), (Path.GetFileName(player.Current.Path), output.Format.SampleRate));
    }

    // ------------------------------------------------------------------ the device

    [Fact]
    public async Task The_device_is_kept_while_paused_and_released_by_a_stop()
    {
        await _nowPlaying.PlayNowAsync(await AddAsync(('A', Cd, 5)), 0);
        HearUntilPlaying('A', Cd);

        _nowPlaying.Pause();
        _nowPlaying.Settle(_player); // before more is taken: all of it is over in no time
        HearUntil(() => _nowPlaying.Current.State == PlayerState.Paused && _engine.IsFadedOut, "it is paused");
        await _player.HoldNextAsync();
        Assert.Equal(new AudioFormat(Cd, 2, IsExclusive: true), _capture.Format);

        _nowPlaying.Stop();
        await _player.HoldNextAsync();
        WaitUntil(() => _capture.Format == default, "it is released");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_device_is_released_when_the_program_ends(bool isPaused)
    {
        await _nowPlaying.PlayNowAsync(await AddAsync(('A', Cd, 5)), 0);
        HearUntilPlaying('A', Cd);
        if (isPaused)
        {
            _nowPlaying.Pause();
            _nowPlaying.Settle(_player); // before more is taken: all of it is over in no time
            HearUntil(() => _nowPlaying.Current.State == PlayerState.Paused && _engine.IsFadedOut, "it is paused");
        }

        await _player.HoldNextAsync();
        Assert.Equal(new AudioFormat(Cd, 2, IsExclusive: true), _capture.Format);
        _player.LetNextStart();
        _output.Listen = () => Hear();

        _nowPlaying.Dispose();
        _player.Dispose(); // before the engine: that would close the device in any case

        Assert.Equal(default, _capture.Format);
    }

    [Fact]
    public async Task A_device_that_is_taken_before_another_rate_stops_playback_with_the_reason()
    {
        await _nowPlaying.PlayNowAsync(await AddAsync(('A', Cd, 1), ('B', High, 1)), 0);
        HearUntilPlaying('A', Cd / 2);
        WaitUntil(() => !_engine.CanJoinPrepared, "the next is prepared");
        _nowPlaying.Settle(_player);
        _capture.Devices = [_dac with { IsInUse = true }];

        HearUntilStopped();

        Assert.Equal(('A', Cd), Assert.Single(_runs));
        _recorder.WaitFor(now => now.LastError is { Error: AudioError.NoOutputDevice });
    }

    [Fact]
    public async Task A_device_that_is_gone_before_another_rate_pauses_playback_at_that_track()
    {
        await _nowPlaying.PlayNowAsync(await AddAsync(('A', Cd, 1), ('B', High, 1)), 0);
        HearUntilPlaying('A', Cd / 2);
        WaitUntil(() => !_engine.CanJoinPrepared, "the next is prepared");
        _nowPlaying.Settle(_player);
        _capture.Devices = [_capture.Devices[0]]; // nobody says so

        HearUntil(() => _nowPlaying.Current.State == PlayerState.Paused, "it is paused");

        Assert.Equal(('B', "Dac"), (TitleOf(_nowPlaying.Current), _nowPlaying.Current.OutputLoss?.Device));
        _capture.Devices = [_capture.Devices[0], _dac];
        _nowPlaying.Play();
        HearUntilStopped();
        Assert.Equal([('A', Cd), ('B', High)], _runs);
    }

    [Fact]
    public async Task A_device_lost_while_paused_is_opened_again_exclusively_by_play()
    {
        await _nowPlaying.PlayNowAsync(await AddAsync(('A', Cd, 3)), 0);
        HearUntilPlaying('A', Cd);
        _nowPlaying.Pause();
        _nowPlaying.Settle(_player); // before more is taken: all of it is over in no time
        HearUntil(() => _nowPlaying.Current.State == PlayerState.Paused && _engine.IsFadedOut, "it is paused");
        await _player.HoldNextAsync();

        _capture.SimulateUnplugged(_dac);
        WaitUntil(() => _capture.Format == default, "it is let go");
        Assert.Equal(PlayerState.Paused, _nowPlaying.Current.State);
        _capture.Devices = [_capture.Devices[0], _dac];
        _nowPlaying.Play();

        HearUntilStopped();
        Assert.Equal('A', Assert.Single(_runs).Title);
        AssertNoFailure();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_mode_changes_once_with_the_device_and_the_same_play_goes_on(bool isPaused)
    {
        await _nowPlaying.PlayNowAsync(await AddAsync(('A', Cd, 5), ('B', High, 1)), 0);
        HearUntilPlaying('A', Cd);
        if (isPaused)
        {
            _nowPlaying.Pause();
            _nowPlaying.Settle(_player); // before more is taken: all of it is over in no time
            HearUntil(() => _nowPlaying.Current.State == PlayerState.Paused && _engine.IsFadedOut, "it is paused");
        }

        await _player.HoldNextAsync();
        _player.LetNextStart();
        var play = _nowPlaying.Current.Playing!.Entry.Id;
        var moves = _breaking.Moves;
        _output.Listen = () => Hear(48);
        _nowPlaying.SetOutputDevice(_dac.Device, isExclusive: false);
        _nowPlaying.SetOutputDevice(_dac.Device, isExclusive: false); // nothing new
        await _player.HoldNextAsync();
        _output.Listen = null;

        Assert.Equal((1, new AudioFormat(48000, 2)), (_breaking.Moves - moves, _capture.Format));
        Assert.Equal((play, isPaused ? PlayerState.Paused : PlayerState.Playing), (_nowPlaying.Current.Playing!.Entry.Id, _nowPlaying.Current.State));
        Assert.InRange(_engine.Position.TotalSeconds, 1, 2);
        WaitUntil(() => _nowPlaying.Current.Position.TotalSeconds is >= 0.9 and <= 2, "the position is published"); // now and then while it plays, and all of this can be sooner
        AssertNoFailure();
    }

    private static void WaitUntil(Func<bool> condition, string what) =>
        Assert.True(SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(20)), $"timed out waiting until {what}");
}
