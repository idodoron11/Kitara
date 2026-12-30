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
public sealed partial class NowPlayingExclusiveTests : LibraryTestBase
{
    private const int Cd = 44100, High = 96000;

    private readonly CaptureAudioOutput _capture = new();
    private readonly CaptureDevice _dac;
    private readonly TriesOutput _output;
    private readonly AudioEngine _engine;
    private readonly BreakingEngine _breaking;
    private readonly InstantTime _waits = new(); // of the engine
    private readonly FakeTime _time = new();
    private readonly Player _player;
    private readonly NowPlaying _nowPlaying;
    private readonly NowPlayingRecorder _recorder;
    private readonly List<(char Title, int Frames)> _runs = []; // of what was heard in full, in order

    public NowPlayingExclusiveTests()
    {
        _dac = new CaptureDevice(new AudioDevice("2", "Dac"), 48000) { ExclusiveRates = [Cd, 48000, High] };
        _capture.Devices = [new CaptureDevice(new AudioDevice("1", "Speakers"), 48000), _dac];
        _output = new TriesOutput(_capture);
        _engine = new AudioEngine(_output, NullLogger<AudioEngine>.Instance, _waits);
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

    /// <summary>Counts how often a device was asked for exclusively, and knows whether it runs.</summary>
    private sealed class TriesOutput(IAudioOutput inner) : ListenedOutput(inner)
    {
        private int _tries;

        private volatile bool _runs;

        public int Tries => Volatile.Read(ref _tries);

        /// <summary>The rates it was asked for exclusively, one after another. A next file that is late opens the device once more at the same one, which doesn't show here.</summary>
        public IEnumerable<int> Rates => _rates.Aggregate(new List<int>(), (rates, rate) =>
        {
            if (rates.LastOrDefault() != rate) rates.Add(rate);
            return rates;
        });

        private readonly System.Collections.Concurrent.ConcurrentQueue<int> _rates = new();

        private void Try(int rate)
        {
            _rates.Enqueue(rate);
            Interlocked.Increment(ref _tries);
        }

        public bool Runs => _runs;

        public override AudioOutputResult Start()
        {
            _runs = true;
            return base.Start();
        }

        public override AudioOutputResult Stop()
        {
            _runs = false;
            return base.Stop();
        }

        public override AudioOutputResult Open(AudioFormat format, AudioDevice? device)
        {
            if (format.IsExclusive) Try(format.SampleRate);
            return base.Open(format, device);
        }

        public override AudioOutputResult Reopen(AudioDevice? device, int sampleRate, bool isExclusive)
        {
            if (isExclusive) Try(sampleRate);
            return base.Reopen(device, sampleRate, isExclusive);
        }
    }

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
        var isExclusive = _capture.Format.IsExclusive;
        var got = isExclusive ? _capture.Drain(buffer) : HearShared(buffer);
        if (isExclusive && _resamples) RoundToLevels(buffer.AsSpan(0, got * 2));
        for (var i = 0; i < got; i++)
        {
            var title = (char)('A' + (buffer[i * 2] / (2000 << 16)) - 1);
            if (buffer[i * 2] == 0 || buffer[i * 2] != LevelOf(title) << 16) continue; // silent, or in a fade
            if (_runs.Count == 0 || _runs[^1].Title != title) _runs.Add((title, 0));
            _runs[^1] = (title, _runs[^1].Frames + 1);
        }

        return got;
    }

    /// <summary>In shared mode a level is only nearly the file's own after resampling, so it is rounded to that.</summary>
    private int HearShared(int[] buffer)
    {
        var shared = new float[buffer.Length];
        var got = _capture.Drain(shared);
        for (var i = 0; i < got * 2; i++)
        {
            var level = (int)Math.Round(shared[i] * 32768 / 2000) * 2000;
            buffer[i] = Math.Abs((shared[i] * 32768) - level) < 40 ? level << 16 : 1;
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

    /// <summary>Hears the fade out of a pause, and waits until the player knows that it is over: a Play before that only turns the fade around.</summary>
    private void HearUntilPaused()
    {
        HearUntil(() => _nowPlaying.Current.State == PlayerState.Paused && !_output.Runs, "it is paused"); // the player stops the output then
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
        HearUntilPaused();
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
            HearUntilPaused();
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
        _capture.Devices = [_dac with { IsTaken = true }];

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
        HearUntilPaused();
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
            HearUntilPaused();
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

    // ------------------------------------------------------------------ shared mode instead

    private void Deny(ExclusiveDenial why) =>
        _capture.Devices = [_capture.Devices[0], _dac with { IsInUse = why == ExclusiveDenial.InUse, RefusesExclusive = why == ExclusiveDenial.Refused }];

    private void Allow() => _capture.Devices = [_capture.Devices[0], _dac];

    private static readonly AudioFormat Shared = new(48000, 2);

    /// <summary>What was heard, each Track with its length in tenths of a second.</summary>
    private (char, int)[] Tenths() => [.. _runs.Select(run => (run.Title, (int)Math.Round(run.Frames / 4800.0)))];

    private void AssertAlwaysSaid(SharedFallback? fallback) =>
        Assert.All(_recorder.Seen.Where(seen => seen.Snapshot.IsPlayingOrPaused), seen => Assert.Equal(fallback, seen.Snapshot.SharedFallback));

    [Theory]
    [InlineData(ExclusiveDenial.InUse)]
    [InlineData(ExclusiveDenial.Refused)]
    public async Task A_denied_device_plays_the_whole_list_in_shared_mode_and_is_tried_only_once(ExclusiveDenial why)
    {
        Deny(why);
        await _nowPlaying.PlayNowAsync(await AddAsync(('A', Cd, 1), ('B', High, 1), ('C', 48000, 1)), 0);
        Assert.Equal((Shared, _dac.Device), (_capture.Format, _capture.OpenDevice!.Device));
        Allow();

        HearUntilStopped();

        Assert.Equal([('A', 10), ('B', 10), ('C', 10)], Tenths());
        Assert.Equal(1, _output.Tries);
        AssertAlwaysSaid(new SharedFallback("Dac", why));
        Assert.Null(_nowPlaying.Current.SharedFallback);
        AssertNoFailure();
    }

    [Fact]
    public async Task In_shared_mode_instead_tracks_of_several_rates_overlap()
    {
        Deny(ExclusiveDenial.InUse);
        _nowPlaying.SetCrossfade(new CrossfadeSettings(TimeSpan.FromSeconds(0.5), TimeSpan.Zero, ExceptAlbums: false, WhenSkipping: true));
        await _nowPlaying.PlayNowAsync(await AddAsync(('A', Cd, 5), ('B', High, 5)), 0);
        HearUntilPlaying('A', 2 * 48000);
        WaitUntil(() => _breaking.Lets > 0 && _nowPlaying.Current.Position == _engine.Position, "the next can start");
        var overlaps = false;
        HearUntil(() =>
        {
            overlaps |= _capture.IsOverlapping;
            return !_nowPlaying.Current.IsPlayingOrPaused;
        }, "it has stopped");

        Assert.Equal((true, 1), (overlaps, _output.Tries));
        AssertNoFailure();
    }

    [Fact]
    public async Task A_skip_a_seek_and_a_pause_stay_in_shared_mode_and_a_start_from_stop_tries_again()
    {
        Deny(ExclusiveDenial.InUse);
        await _nowPlaying.PlayNowAsync(await AddAsync(('A', Cd, 9), ('B', High, 9)), 0);
        HearUntilPlaying('A', 4800);
        Allow();

        _nowPlaying.Next();
        _nowPlaying.Settle(_player);
        HearUntilPlaying('B', 4800);
        _nowPlaying.Seek(TimeSpan.FromSeconds(3));
        _nowPlaying.Settle(_player);
        HearUntil(() => _engine.Position.TotalSeconds > 3.1, "it is there");
        _nowPlaying.Pause();
        _nowPlaying.Settle(_player);
        HearUntilPaused();
        _nowPlaying.Play();
        _nowPlaying.Settle(_player);
        HearUntil(() => _nowPlaying.Current.State == PlayerState.Playing, "it plays again");
        Assert.Equal((1, Shared), (_output.Tries, _capture.Format));
        AssertAlwaysSaid(new SharedFallback("Dac", ExclusiveDenial.InUse));

        _nowPlaying.Stop();
        _nowPlaying.Play(); // while it still fades out
        HearUntil(() => _capture.Format.IsExclusive, "it is exclusive");
        HearUntil(() => _nowPlaying.Current is { State: PlayerState.Playing, SharedFallback: null }, "it says so");
        Assert.Equal((2, new AudioFormat(High, 2, IsExclusive: true)), (_output.Tries, _capture.Format));
    }

    [Fact]
    public async Task Where_shared_mode_does_not_have_the_device_the_default_one_plays_until_a_start_from_stop()
    {
        var (speakers, dac) = (_capture.Devices[0], _capture.Devices[1]);
        _capture.Devices = [speakers, dac with { IsInUse = true, IsNotShared = true }];
        await _nowPlaying.PlayNowAsync(await AddAsync(('A', Cd, 9)), 0);
        HearUntilPlaying('A', 4800);
        Assert.Equal((speakers, "Dac", null), (_capture.OpenDevice, _nowPlaying.Current.MissingDevice, _nowPlaying.Current.SharedFallback));
        _capture.Devices = [speakers, dac with { IsNotShared = true }];

        _nowPlaying.Pause();
        _nowPlaying.Settle(_player);
        HearUntilPaused();
        _nowPlaying.Play();
        _nowPlaying.Settle(_player);
        HearUntil(() => _nowPlaying.Current.State == PlayerState.Playing, "it plays again");
        Assert.Equal((1, Shared, "Dac"), (_output.Tries, _capture.Format, _nowPlaying.Current.MissingDevice));

        _nowPlaying.Stop();
        _nowPlaying.Settle(_player);
        HearUntilStopped();
        _nowPlaying.Play();
        HearUntil(() => _nowPlaying.Current is { State: PlayerState.Playing, MissingDevice: null }, "it plays where it should");
        Assert.Equal((2, true), (_output.Tries, _capture.Format.IsExclusive));
        AssertNoFailure();
    }

    [Fact]
    public async Task Play_after_the_end_of_the_list_tries_again()
    {
        Deny(ExclusiveDenial.Refused);
        await _nowPlaying.PlayNowAsync(await AddAsync(('A', Cd, 1)), 0);
        HearUntilStopped();
        Allow();

        _nowPlaying.Play();

        HearUntil(() => _nowPlaying.Current.State == PlayerState.Playing, "it plays");
        Assert.Equal((new AudioFormat(Cd, 2, IsExclusive: true), null), (_capture.Format, _nowPlaying.Current.SharedFallback));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_track_that_breaks_is_passed_over_without_trying_again(bool isMissing)
    {
        Deny(ExclusiveDenial.InUse);
        await _nowPlaying.PlayNowAsync(await AddAsync(('A', Cd, 9), ('B', Cd, 9), ('C', High, 9)), 0);
        HearUntilPlaying('A', 4800);
        Allow();

        if (isMissing)
        {
            File.WriteAllText(Path.Combine(_music, "B.wav"), "broken");
            _nowPlaying.Next();
        }
        else
        {
            _breaking.BreakFile(Path.Combine(_music, "A.wav"));
        }

        var next = isMissing ? 'C' : 'B';
        HearUntil(() => TitleOf(_nowPlaying.Current) == next, "another plays");
        _nowPlaying.Settle(_player);
        HearUntilPlaying(next, 480);

        Assert.Equal(Shared, _capture.Format);
        AssertAlwaysSaid(new SharedFallback("Dac", ExclusiveDenial.InUse));
    }

    [Theory]
    [InlineData(ExclusiveDenial.InUse)]
    [InlineData(ExclusiveDenial.Refused)]
    public async Task A_device_that_is_denied_before_another_rate_plays_that_track_in_full_in_shared_mode(ExclusiveDenial why)
    {
        await _nowPlaying.PlayNowAsync(await AddAsync(('A', Cd, 1), ('B', 48000, 1), ('C', High, 1)), 0);
        HearUntilPlaying('A', Cd / 2);
        WaitUntil(() => !_engine.CanJoinPrepared, "the next is prepared");
        _nowPlaying.Settle(_player);
        Deny(why);

        HearUntilStopped();

        Assert.Equal([('A', Cd), ('B', 48000)], _runs.Take(2));
        Assert.Equal(('C', 10), Tenths()[2]);
        Assert.Equal(why == ExclusiveDenial.InUse ? 5 : 2, _output.Tries); // for A and for B, which waits a little for a device that was its own until then
        Assert.All(_recorder.Seen.Where(seen => seen.Snapshot.IsPlayingOrPaused), seen =>
            Assert.Equal(TitleOf(seen.Snapshot) == 'A' ? null : new SharedFallback("Dac", why), seen.Snapshot.SharedFallback));
        AssertNoFailure();
    }

    [Fact]
    public async Task Another_choice_of_the_output_tries_again_and_the_same_one_does_not()
    {
        Deny(ExclusiveDenial.InUse);
        await _nowPlaying.PlayNowAsync(await AddAsync(('A', Cd, 9)), 0);
        HearUntilPlaying('A', 4800);
        Allow();
        _output.Listen = () => Hear(48);

        _nowPlaying.SetOutputDevice(_dac.Device, isExclusive: true);
        await _player.HoldNextAsync();
        Assert.Equal(Shared, _capture.Format);
        _nowPlaying.SetOutputDevice(_dac.Device, isExclusive: false);
        await _player.HoldNextAsync();
        Assert.Equal((Shared, null), (_capture.Format, _player.Current.SharedFallback));
        _nowPlaying.SetOutputDevice(_dac.Device, isExclusive: true);
        await _player.HoldNextAsync();
        _output.Listen = null;

        Assert.Equal((new AudioFormat(Cd, 2, IsExclusive: true), null), (_capture.Format, _player.Current.SharedFallback));
        Assert.Equal(PlayerState.Playing, _player.Current.State);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_device_lost_in_shared_mode_instead_is_tried_exclusively_when_it_comes_back(bool isStillInUse)
    {
        Deny(ExclusiveDenial.InUse);
        await _nowPlaying.PlayNowAsync(await AddAsync(('A', Cd, 3)), 0);
        HearUntilPlaying('A', 48000);
        _nowPlaying.Settle(_player);

        _capture.SimulateUnplugged(_capture.Devices[1]);
        HearUntil(() => _nowPlaying.Current.State == PlayerState.Paused, "it is paused");
        Assert.Equal(("Dac", null), (_nowPlaying.Current.OutputLoss?.Device, _nowPlaying.Current.SharedFallback));
        if (isStillInUse) _capture.Devices = [_capture.Devices[0], _dac with { IsInUse = true }];
        else Allow();
        _nowPlaying.Play();
        WaitUntil(() => _nowPlaying.Current.State == PlayerState.Playing, "it plays again");

        Assert.Equal(!isStillInUse, _capture.Format.IsExclusive);
        Assert.Equal(isStillInUse ? new SharedFallback("Dac", ExclusiveDenial.InUse) : null, _nowPlaying.Current.SharedFallback);
    }

    [Fact]
    public async Task A_device_that_was_missing_for_a_while_is_tried_exclusively_when_it_comes_back()
    {
        Deny(ExclusiveDenial.InUse);
        await _nowPlaying.PlayNowAsync(await AddAsync(('A', Cd, 9)), 0);
        HearUntilPlaying('A', 48000);
        _nowPlaying.Settle(_player);
        _capture.SimulateUnplugged(_capture.Devices[1]);
        HearUntil(() => _nowPlaying.Current.State == PlayerState.Paused, "it is paused");
        _nowPlaying.Play();
        WaitUntil(() => _nowPlaying.Current is { State: PlayerState.Playing, MissingDevice: "Dac" }, "the default one plays");
        _nowPlaying.Pause();
        _nowPlaying.Settle(_player);
        HearUntilPaused();
        await _player.HoldNextAsync();
        Allow();

        _nowPlaying.Play();

        WaitUntil(() => _nowPlaying.Current is { State: PlayerState.Playing, MissingDevice: null }, "it plays where it should");
        Assert.Equal((new AudioFormat(Cd, 2, IsExclusive: true), null), (_capture.Format, _nowPlaying.Current.SharedFallback));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // when it is opened for the next Track
    public async Task Play_after_an_error_of_the_output_tries_again(bool isPlaying)
    {
        Deny(ExclusiveDenial.InUse);
        await _nowPlaying.PlayNowAsync(await AddAsync(('A', Cd, 9), ('B', Cd, 9)), 0);
        HearUntilPlaying('A', 4800);
        _nowPlaying.Settle(_player);
        _capture.Devices = [_capture.Devices[0], _dac with { IsTaken = true }];
        if (isPlaying) _capture.SimulateError("Another program has it now.");
        else _breaking.BreakFile(Path.Combine(_music, "A.wav"));
        HearUntil(() => _nowPlaying.Current is { State: PlayerState.Stopped, LastError.IsOfOutput: true }, "it has failed");
        Allow();

        _nowPlaying.Play();

        WaitUntil(() => _nowPlaying.Current.State == PlayerState.Playing, "it plays");
        Assert.Equal(new AudioFormat(Cd, 2, IsExclusive: true), _capture.Format);
    }

    [Fact]
    public async Task Another_choice_that_finds_the_file_broken_stops_after_the_current_track_as_asked()
    {
        _nowPlaying.SetOutputDevice(null);
        await _nowPlaying.PlayNowAsync(await AddAsync(('A', Cd, 9), ('B', Cd, 9)), 0);
        HearUntilPlaying('A', 4800);
        _nowPlaying.SetStopAfter(_nowPlaying.Current.Playing!.Entry.Id);
        _nowPlaying.Settle(_player);
        _capture.SimulateUnplugged(_capture.Devices[0]);
        WaitUntil(() => _capture.Format == default, "it is lost");
        Assert.Equal(PlayerState.Playing, (await _player.HoldNextAsync()).State); // it waits for another device
        File.WriteAllText(Path.Combine(_music, "A.wav"), "broken");

        _nowPlaying.SetOutputDevice(_dac.Device);
        await _player.HoldNextAsync();
        await _nowPlaying.QueueLastAsync([]); // after all that the player said

        Assert.Equal((PlayerState.Stopped, 'A'), (_nowPlaying.Current.State, TitleOf(_nowPlaying.Current)));
        Assert.NotNull(_nowPlaying.Current.LastError);
    }

    [Fact]
    public async Task Another_choice_is_told_apart_also_when_nothing_plays_and_starts_nothing()
    {
        await _nowPlaying.PlayNowAsync(await AddAsync(('A', Cd, 1), ('B', Cd, 1)), 0);
        _nowPlaying.SetStopAfter(_nowPlaying.Current.Playing!.Entry.Id);
        HearUntilStopped();
        var choice = _nowPlaying.Current.OutputChoice;

        _nowPlaying.SetOutputDevice(null);

        WaitUntil(() => _nowPlaying.Current.OutputChoice == choice + 1, "it is told");
        await _nowPlaying.QueueLastAsync([]);
        Assert.Equal((PlayerState.Stopped, 'A'), (_nowPlaying.Current.State, TitleOf(_nowPlaying.Current)));
        AssertNoFailure();
        _nowPlaying.Stop();
        _nowPlaying.SetOutputDevice(_dac.Device);
        WaitUntil(() => _nowPlaying.Current.OutputChoice == choice + 2, "it is told again");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_exclusive_device_lost_while_it_plays_pauses_and_can_then_be_denied(bool isMissing)
    {
        await _nowPlaying.PlayNowAsync(await AddAsync(('A', Cd, 3)), 0);
        HearUntilPlaying('A', Cd);
        _nowPlaying.Settle(_player);

        _capture.SimulateUnplugged(_dac);
        HearUntil(() => _nowPlaying.Current.State == PlayerState.Paused, "it is paused");
        Assert.Equal(("Dac", null), (_nowPlaying.Current.OutputLoss?.Device, _nowPlaying.Current.SharedFallback));
        Assert.InRange(_nowPlaying.Current.Position.TotalSeconds, 1, 1.1);
        if (!isMissing) _capture.Devices = [_capture.Devices[0], _dac with { IsInUse = true }];
        _nowPlaying.Play();
        WaitUntil(() => _nowPlaying.Current.State == PlayerState.Playing, "it plays again");

        Assert.Equal(Shared, _capture.Format);
        Assert.Equal(isMissing ? "Dac" : null, _nowPlaying.Current.MissingDevice);
        Assert.Equal(isMissing ? null : new SharedFallback("Dac", ExclusiveDenial.InUse), _nowPlaying.Current.SharedFallback);
    }

    [Fact]
    public async Task What_opened_paused_tries_again_when_it_first_plays_and_only_then_says_why()
    {
        await AddAsync(('A', Cd, 9));
        Deny(ExclusiveDenial.InUse);
        var opened = await _player.OpenPausedAsync(Path.Combine(_music, "A.wav"), TimeSpan.FromSeconds(2));
        Assert.Equal((PlayerState.Paused, null, Shared), (opened.State, opened.SharedFallback, _capture.Format));

        _player.Play();
        await _player.HoldNextAsync();
        Assert.Equal((PlayerState.Playing, new SharedFallback("Dac", ExclusiveDenial.InUse)), (_player.Current.State, _player.Current.SharedFallback));

        await _player.OpenPausedAsync(Path.Combine(_music, "A.wav"), TimeSpan.FromSeconds(2));
        Allow();
        _player.Play();
        await _player.HoldNextAsync();
        Assert.Equal((PlayerState.Playing, null), (_player.Current.State, _player.Current.SharedFallback));
        Assert.Equal((new AudioFormat(Cd, 2, IsExclusive: true), 2.0), (_capture.Format, _engine.Position.TotalSeconds));
    }

    private static void WaitUntil(Func<bool> condition, string what) =>
        Assert.True(SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(20)), $"timed out waiting until {what}");
}
