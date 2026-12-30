using Kitara.Audio;

namespace Kitara.Playback.Tests;

/// <summary>The <b>Now Playing list</b> on a device that is open exclusively and gets every Track at one rate, or those above it.</summary>
public sealed partial class NowPlayingExclusiveTests
{
    private bool _resamples; // also what the device gets exclusively: a level is then only nearly the file's own

    private static void RoundToLevels(Span<int> samples)
    {
        foreach (ref var sample in samples)
        {
            var level = (int)Math.Round(sample / 65536.0 / 2000) * 2000;
            sample = Math.Abs((sample / 65536.0) - level) < 40 ? level << 16 : 1;
        }
    }

    private void SetFixedRate(FixedRate? rate)
    {
        _resamples = true;
        _nowPlaying.SetOutputDevice(_dac.Device, isExclusive: true, rate);
    }

    /// <summary>Changes the rate while the device takes what it needs to fall silent.</summary>
    private async Task ChangeFixedRateAsync(FixedRate? rate)
    {
        _output.Listen = () => Hear(48);
        SetFixedRate(rate);
        await _player.HoldNextAsync();
        _player.LetNextStart();
        await _player.HoldNextAsync(); // that has been done
        _player.LetNextStart();
        _output.Listen = null;
    }

    private static AudioFormat ExclusiveAt(int rate) => new(rate, 2, IsExclusive: true);

    /// <summary>What was heard at one rate, each Track with its length in tenths of a second.</summary>
    private (char, int)[] TenthsAt(int rate) => [.. _runs.Select(run => (run.Title, (int)Math.Round(run.Frames * 10.0 / rate)))];

    [Fact]
    public async Task Tracks_of_several_rates_join_at_the_fixed_one()
    {
        SetFixedRate(new FixedRate(High));
        await _nowPlaying.PlayNowAsync(await AddAsync(('A', Cd, 1), ('B', High, 1), ('C', 48000, 1)), 0);

        HearUntilStopped();

        Assert.Equal([('A', 10), ('B', 10), ('C', 10)], TenthsAt(High));
        Assert.Equal([High], _output.Rates);
        AssertNoFailure();
    }

    [Fact]
    public async Task Tracks_of_several_rates_overlap_at_the_fixed_one()
    {
        SetFixedRate(new FixedRate(High));
        _nowPlaying.SetCrossfade(new CrossfadeSettings(TimeSpan.FromSeconds(0.5), TimeSpan.Zero, ExceptAlbums: false, WhenSkipping: true));
        await _nowPlaying.PlayNowAsync(await AddAsync(('A', Cd, 5), ('B', 48000, 5)), 0);
        HearUntilPlaying('A', 2 * High);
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
    public async Task Only_tracks_with_a_higher_rate_are_sent_at_the_fixed_one()
    {
        SetFixedRate(new FixedRate(48000, OnlyFromHigher: true));
        await _nowPlaying.PlayNowAsync(await AddAsync(('A', Cd, 1), ('B', High, 1), ('C', 48000, 1)), 0);

        HearUntilStopped();

        Assert.Equal(('A', Cd), _runs[0]); // unchanged
        Assert.Equal([('B', 10), ('C', 10)], TenthsAt(48000).Skip(1));
        Assert.Equal([Cd, 48000], _output.Rates);
        AssertNoFailure();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Another_fixed_rate_opens_the_device_once_and_the_same_play_goes_on(bool isPaused)
    {
        await _nowPlaying.PlayNowAsync(await AddAsync(('A', Cd, 9), ('B', 48000, 1)), 0);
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
        var (moves, place) = (_breaking.Moves, _engine.Position);

        await ChangeFixedRateAsync(new FixedRate(High));
        await ChangeFixedRateAsync(new FixedRate(High)); // nothing new

        Assert.Equal((1, ExclusiveAt(High)), (_breaking.Moves - moves, _capture.Format));
        Assert.Equal((play, isPaused ? PlayerState.Paused : PlayerState.Playing), (_nowPlaying.Current.Playing!.Entry.Id, _nowPlaying.Current.State));
        Assert.InRange(_engine.Position - place, TimeSpan.FromMilliseconds(-1), TimeSpan.FromMilliseconds(100));
        _runs.Clear();
        _nowPlaying.Play();
        _nowPlaying.Settle(_player);
        HearUntilStopped();
        Assert.Equal(['A', 'B'], _runs.Select(run => run.Title));
        Assert.Equal(10, TenthsAt(High)[1].Item2);
        Assert.Equal(1, _breaking.Moves - moves); // they joined
        AssertNoFailure();
    }

    [Fact]
    public async Task A_change_that_only_the_next_track_needs_leaves_the_device_open_until_that()
    {
        await _nowPlaying.PlayNowAsync(await AddAsync(('A', 48000, 3), ('B', High, 1), ('C', High, 1)), 0);
        HearUntilPlaying('A', 48000);
        await _player.HoldNextAsync();
        _player.LetNextStart();
        var moves = _breaking.Moves;

        await ChangeFixedRateAsync(new FixedRate(48000));
        await ChangeFixedRateAsync(null);
        await ChangeFixedRateAsync(new FixedRate(48000, OnlyFromHigher: true));
        Assert.Equal((0, 1), (_breaking.Moves - moves, _output.Tries));
        await ChangeFixedRateAsync(null);
        _nowPlaying.Settle(_player);
        HearUntilStopped();

        Assert.Equal([('A', 3 * 48000), ('B', High), ('C', High)], _runs);
        Assert.Equal(0, _breaking.Moves - moves);
        Assert.Equal([48000, High], _output.Rates);
        AssertNoFailure();
    }

    [Theory]
    [InlineData(Cd, true)] // it has to wait for its rate, and then not any more
    [InlineData(High, false)] // the other way round
    public async Task The_next_track_starts_by_itself_after_a_change_that_leaves_the_device_open(int second, bool joins)
    {
        if (!joins) SetFixedRate(new FixedRate(48000));
        var first = joins ? High : 48000;
        await _nowPlaying.PlayNowAsync(await AddAsync(('A', first, 3), ('B', second, 1)), 0);
        HearUntilPlaying('A', first);
        WaitUntil(() => joins ? !_engine.CanJoinPrepared : _breaking.Lets > 0, "the next is prepared");
        _nowPlaying.Settle(_player);

        SetFixedRate(joins ? new FixedRate(High) : null); // and nothing else is asked of the player
        WaitUntil(() => _engine.CanJoinPrepared == joins, "the change has been taken");
        HearUntilStopped();

        Assert.Equal([('A', 30), ('B', 10)], [TenthsAt(first)[0], TenthsAt(High)[1]]);
        Assert.Equal(joins ? [High] : [48000, High], _output.Rates);
        AssertNoFailure();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_skip_under_way_ends_at_the_new_rate(bool crossfades)
    {
        if (crossfades) _nowPlaying.SetCrossfade(new CrossfadeSettings(TimeSpan.FromSeconds(1), TimeSpan.Zero, ExceptAlbums: false, WhenSkipping: true));
        await _nowPlaying.PlayNowAsync(await AddAsync(('A', Cd, 5), ('B', Cd, 6), ('C', 48000, 1)), 0); // B is long enough to overlap
        HearUntilPlaying('A', Cd);
        _nowPlaying.Next();
        _nowPlaying.Settle(_player);
        Take(4800);
        Assert.Equal((crossfades, true), (_capture.IsOverlapping, _nowPlaying.Current.State == PlayerState.Playing && TitleOf(_nowPlaying.Current) == 'B'));
        var moves = _breaking.Moves;

        await ChangeFixedRateAsync(new FixedRate(High));

        // The overlap goes on at the new rate; a Track that only fades out keeps the one it has.
        Assert.Equal((crossfades ? 1 : 0, crossfades), (_breaking.Moves - moves, _capture.IsOverlapping));
        _nowPlaying.SetCrossfade(null);
        _nowPlaying.Settle(_player);
        HearUntilStopped();
        Assert.Equal(['B', 'C'], _runs.Select(run => run.Title).Distinct().Except(['A']));
        if (!crossfades) Assert.Equal(60, TenthsAt(High)[^2].Item2);
        Assert.Equal(10, TenthsAt(High)[^1].Item2);
        Assert.Equal([Cd, High], _output.Rates);
        Assert.Equal(crossfades ? 1 : 0, _breaking.Moves - moves);
        AssertNoFailure();
    }

    /// <summary>Hears exactly so many frames, whatever they are.</summary>
    private void Take(int frames) => Assert.Equal(frames, TakeWhile(() => true, $"{frames} frames are heard", frames));

    /// <summary>Hears frames as long as the condition holds, and gives how many: unlike with <see cref="HearUntil"/>, none is taken that isn't counted.</summary>
    private int TakeWhile(Func<bool> condition, string until, int most = int.MaxValue)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        var taken = 0;
        while (taken < most && condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"timed out waiting until {until}; heard {string.Join(", ", _runs)}; {_player.Current}");
            var got = Hear(Math.Min(48, most - taken));
            taken += got;
            if (got == 0) Thread.Sleep(1);
        }

        return taken;
    }

    [Fact]
    public async Task A_stop_fades_out_at_the_rate_it_has()
    {
        await _nowPlaying.PlayNowAsync(await AddAsync(('A', Cd, 5)), 0);
        HearUntilPlaying('A', Cd);
        _nowPlaying.Stop();
        _nowPlaying.Settle(_player);
        Take(4800);
        var moves = _breaking.Moves;

        await ChangeFixedRateAsync(new FixedRate(High));

        Assert.Equal((0, ExclusiveAt(Cd)), (_breaking.Moves - moves, _capture.Format));
        HearUntil(() => _capture.Format == default, "the device is released");
        Assert.Equal([Cd], _output.Rates);
        AssertNoFailure();
    }

    [Theory]
    [InlineData(Cd, 48000)]
    [InlineData(48000, High)] // the Track that has started has its own rate already
    [InlineData(High, Cd)]
    public async Task Tracks_that_overlap_go_on_together_at_the_new_rate(int first, int second)
    {
        SetFixedRate(new FixedRate(High));
        _nowPlaying.SetCrossfade(new CrossfadeSettings(TimeSpan.FromSeconds(1), TimeSpan.Zero, ExceptAlbums: false, WhenSkipping: false));
        await _nowPlaying.PlayNowAsync(await AddAsync(('A', first, 5), ('B', second, 6), ('C', first, 2)), 0);
        HearUntilPlaying('A', 2 * High);
        WaitUntil(() => _breaking.Lets > 0 && _nowPlaying.Current.Position == _engine.Position, "the next can start");
        HearUntil(() => _capture.IsOverlapping, "they overlap");
        Take(4800);
        WaitUntil(() => TitleOf(_nowPlaying.Current) == 'B', "B has started");
        _nowPlaying.Settle(_player);
        var (moves, place) = (_breaking.Moves, _engine.Position);

        await ChangeFixedRateAsync(null);

        Assert.Equal((second == High ? 0 : 1, true, ExclusiveAt(second)), (_breaking.Moves - moves, _capture.IsOverlapping, _capture.Format));
        Assert.InRange(_engine.Position - place, TimeSpan.FromMilliseconds(-1), TimeSpan.FromMilliseconds(100));
        _nowPlaying.Settle(_player);
        HearUntilStopped();
        Assert.Equal(['B', 'C'], _runs.Select(run => run.Title).Distinct().Except(['A']));
        Assert.Equal(20, TenthsAt(first)[^1].Item2);
        AssertNoFailure();
    }

    [Fact]
    public async Task A_skip_that_can_no_longer_overlap_fades_out_as_without_a_crossfade()
    {
        SetFixedRate(new FixedRate(48000));
        _nowPlaying.SetCrossfade(new CrossfadeSettings(TimeSpan.FromSeconds(1), TimeSpan.Zero, ExceptAlbums: false, WhenSkipping: true));
        await _nowPlaying.PlayNowAsync(await AddAsync(('A', 48000, 5), ('B', High, 6)), 0);
        HearUntilPlaying('A', 48000);
        _nowPlaying.Settle(_player);
        _nowPlaying.Next();
        _nowPlaying.Settle(_player); // it starts with the next frame that the device takes
        var moves = _breaking.Moves;

        await ChangeFixedRateAsync(null);
        var faded = TakeWhile(() => _capture.Format != ExclusiveAt(High), "B has its rate");
        HearUntilStopped();

        Assert.InRange(faded, 24000, 24000 + 4800); // the half second of a skip
        Assert.Equal(('B', 6 * High), _runs[^1]);
        Assert.Equal(0, _breaking.Moves - moves);
        AssertNoFailure();
    }

    [Fact]
    public async Task In_shared_mode_instead_another_fixed_rate_changes_nothing_until_playback_starts_from_stop()
    {
        Deny(ExclusiveDenial.InUse);
        SetFixedRate(new FixedRate(High));
        await _nowPlaying.PlayNowAsync(await AddAsync(('A', Cd, 9)), 0);
        HearUntilPlaying('A', 4800);
        Allow();
        var moves = _breaking.Moves;

        await ChangeFixedRateAsync(new FixedRate(Cd));
        HearUntilPlaying('A', 9600);

        Assert.Equal((0, 1, Shared), (_breaking.Moves - moves, _output.Tries, _capture.Format));
        AssertAlwaysSaid(new SharedFallback("Dac", ExclusiveDenial.InUse));

        _nowPlaying.Stop();
        await _player.HoldNextAsync();
        _nowPlaying.Play();
        await _player.HoldNextAsync();
        WaitUntil(() => _capture.Format == ExclusiveAt(Cd), "it is exclusive, at the rate chosen last");
        WaitUntil(() => _nowPlaying.Current is { State: PlayerState.Playing, SharedFallback: null }, "that is said"); // the device is open before
        AssertNoFailure();
    }

    [Fact]
    public async Task A_device_that_is_denied_when_the_rate_changes_goes_on_in_shared_mode()
    {
        await _nowPlaying.PlayNowAsync(await AddAsync(('A', Cd, 5)), 0);
        HearUntilPlaying('A', Cd);
        Deny(ExclusiveDenial.Refused);

        await ChangeFixedRateAsync(new FixedRate(High));

        Assert.Equal((PlayerState.Playing, Shared, new SharedFallback("Dac", ExclusiveDenial.Refused)), (_nowPlaying.Current.State, _capture.Format, _player.Current.SharedFallback));
        HearUntilStopped();
        AssertNoFailure();
    }
}
