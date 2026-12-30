using Kitara.Audio;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Playback.Tests;

/// <summary>
/// A file that is opened with a crossfade while another plays, measured on what is heard. A third one is
/// below zero on the left, so it cannot be taken for the first.
/// </summary>
public sealed class SkipCrossfadeTests : OverlapTestBase
{
    private const int Cut = Rate / 200;

    private readonly string _long, _third;

    public SkipCrossfadeTests()
    {
        _long = Write("long.wav", 8, 1, 0);
        _third = Write("third.wav", 8, -1, 0);
    }

    /// <summary>Plays a file on the left for a second.</summary>
    private async Task PlayAsync(string? path = null)
    {
        await _player.OpenAsync(path ?? _long);
        ListenTo(_heard.Count + Rate);
    }

    /// <summary>Opens the file beside what plays, with the usual overlap, and returns once it can start: after a cut, when two are heard.</summary>
    private async Task SkipAsync(string path)
    {
        var starts = _counting.Starts;
        Assert.Null((await _player.OpenAsync(path, Overlap)).LastError);
        ListenUntilStarted(starts);
    }

    private void ListenUntilStarted(int startsBefore) => ListenThroughCut(() => _counting.Starts > startsBefore, "the file can start");

    /// <summary>
    /// Listens for as long as a cut takes, unless the condition is met sooner, and then only waits. What follows a cut is up to the player: listening
    /// on meanwhile would hear the file to its end, should that be held up.
    /// </summary>
    private void ListenThroughCut(Func<bool> condition, string what)
    {
        var cut = _heard.Count + Cut;
        while (!condition() && _heard.Count < cut) Listen(48);
        WaitUntil(condition, what);
    }

    /// <summary>Plays the first file and skips to the second, up to a point of their overlap.</summary>
    private async Task SkipIntoOverlapAsync(double seconds)
    {
        await PlayAsync();
        await SkipAsync(_new);
        ListenTo(_heard.Count + (int)(seconds * Rate));
    }

    /// <summary>From frame <paramref name="start"/> on, one gain falls from <paramref name="from"/> over <paramref name="period"/> while the other rises over half a second.</summary>
    private void AssertOverlap(int start, int period, double from, Func<(float Left, float Right), (double Old, double New)> gains)
    {
        for (var i = 480; i < _heard.Count - start; i++) // the files themselves rise in the first 10 ms
        {
            var (old, rising) = (from * Math.Max(0, 1 - ((double)i / period)), Math.Min(1, i / (Rate / 2.0)));
            var sum = Math.Max(1, old + rising);
            var heard = gains(_heard[start + i]);
            Assert.True(
                Math.Abs(heard.Old - (old / sum)) < 2e-3 && Math.Abs(heard.New - (rising / sum)) < 2e-3,
                $"frame {i} of the overlap: {heard}, not {(old / sum, rising / sum)}");
        }
    }

    [Theory]
    [InlineData(8, 1)]
    [InlineData(2, 0.5)] // half a second is left of it
    public async Task The_old_file_fades_out_over_the_period_or_what_is_left_while_the_new_one_starts(int seconds, double expected)
    {
        await PlayAsync(Write("first.wav", seconds, 1, 0));
        ListenTo(Rate * 3 / 2);
        var start = _heard.Count;

        var opened = await _player.OpenAsync(_new, Overlap);
        Assert.Equal((PlayerState.Playing, _new, TimeSpan.FromSeconds(8), TimeSpan.Zero), (opened.State, opened.Path, opened.Duration, opened.Position));
        ListenTo(start + (Rate * 2));

        AssertNoClick();
        AssertGains(_heard[start - 1], 1, 0);
        AssertOverlap(start, (int)(expected * Rate), from: 1, heard => (heard.Left / Level, heard.Right / Level));
        WaitUntil(() => _player.Current.Position > TimeSpan.FromSeconds(1.9), "the position is that of the new one");
        Assert.DoesNotContain(_recorder.Seen, seen => seen.Snapshot.HasEnded || seen.Snapshot.JoinCount > 0);
        File.Delete(Path.Combine(_folder, "first.wav")); // it is closed
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task During_an_overlap_the_old_file_is_cut_before_a_third_starts(bool byItself)
    {
        if (byItself) await PlayIntoOverlapAsync(0.2);
        else await SkipIntoOverlapAsync(0.2);
        var asked = _heard.Count;

        await SkipAsync(_third);
        var start = _heard.Count;
        Assert.InRange(start - asked, Cut, Cut + 480);
        ListenTo(start + (Rate * 2));

        AssertNoClick();
        Assert.All(_heard.Skip(asked).Take(start - asked), heard => Assert.True(heard.Left >= 0));
        Assert.InRange(_heard[start - 1].Left, 0, 1.01f * Level / Cut); // the first is gone with this frame, and the third has not begun
        var reached = _heard[start - 1].Right / Level;
        Assert.InRange(reached, 0.39, 0.45); // where the second had come to in its own fade in
        AssertOverlap(start, Rate, reached, heard => (heard.Right / Level, -heard.Left / Level));
        Assert.Equal((PlayerState.Playing, _third), (_player.Current.State, _player.Current.Path));
    }

    /// <summary>Several skips while the first of them still waits for its file: each file opens as soon as it may.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Many_quick_skips_end_on_the_last_file(bool isHeardMeanwhile)
    {
        using var mayOpen = new SemaphoreSlim(0);
        using var opening = new SemaphoreSlim(0);
        await PlayAsync();
        _counting.Opening = () =>
        {
            opening.Release();
            Assert.True(mayOpen.Wait(TimeSpan.FromSeconds(20)));
        };
        string[] files = [_new, _other, _new, _other, _third];
        var skips = files.Select(file => _player.OpenAsync(file, Overlap)).ToArray();

        Assert.True(await opening.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken));
        ListenTo(_heard.Count + (Rate / 4)); // the first file goes on while the next one opens
        AssertGains(_heard[^1], 1, 0);
        var starts = 0;
        for (var i = 0; i < files.Length; i++)
        {
            starts = _counting.Starts;
            mayOpen.Release();
            Assert.Equal(files[i], (await skips[i]).Path);
            // Then this one is heard already when the next is asked for: more than a cut, but nothing of the whole period.
            if (isHeardMeanwhile && i < files.Length - 1) ListenTo(_heard.Count + 960);
        }

        var asked = _heard.Count;
        ListenUntilStarted(starts); // after one cut at most
        Assert.InRange(_heard.Count - asked, 0, Cut + 480);
        ListenTo(_heard.Count + (Rate * 2));

        AssertNoClick();
        AssertGains(_heard[^1], -1, 0); // and nothing else any more
        Assert.Equal((PlayerState.Playing, _third), (_player.Current.State, _player.Current.Path));
        if (!isHeardMeanwhile) Assert.All(_heard, heard => Assert.Equal(0, heard.Right)); // of those in between there is nothing
    }

    public enum Moment { BeforeTheFirstSample, InTheOverlap, WhileAnotherIsCut }

    public static TheoryData<Moment> Moments => [.. Enum.GetValues<Moment>()];

    public static TheoryData<Moment, bool> MomentsAndFades => [.. Enum.GetValues<Moment>().SelectMany(moment => new[] { (moment, true), (moment, false) })];

    /// <summary>Skips, up to the moment; for the last one a second time, with the cut not heard yet.</summary>
    private async Task<string> SkipToAsync(Moment moment)
    {
        await SkipIntoOverlapAsync(moment == Moment.BeforeTheFirstSample ? 0 : 0.2);
        if (moment != Moment.WhileAnotherIsCut) return _new;
        await _player.OpenAsync(_third, Overlap);
        return _third;
    }

    private static readonly Dictionary<string, (double Left, double Right)> Sides = new() { ["new.wav"] = (0, 1), ["third.wav"] = (-1, 0), ["other.wav"] = (1, 1) };

    private void AssertOnly(string path, Moment moment = default)
    {
        var (left, right) = Sides[Path.GetFileName(path)];
        AssertGains(_heard[^1], left, right);
        Assert.Equal((PlayerState.Playing, path), (_player.Current.State, _player.Current.Path));
        AssertNoClick(cuts: moment == Moment.WhileAnotherIsCut ? 2 : 1);
    }

    [Theory]
    [MemberData(nameof(MomentsAndFades))]
    public async Task A_pause_goes_silent_and_play_goes_on(Moment moment, bool smooth)
    {
        _player.SetSmoothFades(smooth);
        var path = await SkipToAsync(moment);
        var asked = _heard.Count;

        _player.Pause();
        await _player.HoldNextAsync(); // it has reached the player
        ListenUntil(() => _heard[^1] == (0, 0) && _capture.IsFadedOut, "it is silent");
        Assert.InRange(_heard.Count - asked, (smooth ? Rate / 2 : Cut) - 2, (smooth ? Rate / 2 : Cut) + 48); // as any pause
        Assert.Equal((PlayerState.Paused, path), (_player.Current.State, _player.Current.Path));
        if (moment != Moment.InTheOverlap) Assert.Equal(TimeSpan.Zero, _player.Current.Position);

        _player.Play();
        ListenUntil(() => _heard[^1] != (0, 0), "it plays again");
        if (moment == Moment.InTheOverlap && !smooth)
        {
            ListenTo(_heard.Count + (Rate / 10));
            Assert.True(_heard[^1] is { Left: > 0, Right: > 0 }, "both go on");
        }

        ListenTo(_heard.Count + (Rate * 2));
        AssertOnly(path, moment);
    }

    [Theory]
    [MemberData(nameof(Moments))]
    public async Task A_stop_fades_out_all_that_is_heard(Moment moment)
    {
        var path = await SkipToAsync(moment);
        var asked = _heard.Count;

        _player.Stop();
        WaitUntil(() => _player.Current.State == PlayerState.Stopped, "it has stopped"); // HoldNextAsync would keep the new one from starting
        Assert.Equal((PlayerState.Stopped, path, TimeSpan.Zero), (_player.Current.State, _player.Current.Path, _player.Current.Position));
        ListenUntil(() => _heard[^1] == (0, 0), "it is silent");

        AssertNoClick();
        if (moment == Moment.BeforeTheFirstSample) Assert.All(_heard[asked..], frame => Assert.Equal(0, frame.Right)); // the new one doesn't start any more
        _player.Play();
        ListenUntil(() => _heard[^1] != (0, 0), "it starts again");
        ListenTo(_heard.Count + Rate);
        AssertOnly(path);
    }

    [Theory]
    [MemberData(nameof(Moments))]
    public async Task A_seek_goes_to_the_place_in_the_new_file_and_ends_the_others(Moment moment)
    {
        var path = await SkipToAsync(moment);
        var asked = _heard.Count;

        _player.Seek(TimeSpan.FromSeconds(5));
        await _player.HoldNextAsync();
        Assert.Equal((PlayerState.Playing, path, TimeSpan.FromSeconds(5)), (_player.Current.State, _player.Current.Path, _player.Current.Position));
        var side = path == _new ? (0, Level) : (-Level, 0f);
        ListenUntil(() => _heard[^1] == side, "only the new one is heard");

        // The cut, and up again from silence: over 5 ms after a cut, over a quarter of a second into another file.
        Assert.InRange(_heard.Count - asked, 0, (Rate / 4) + (4 * Cut));
        AssertOnly(path, moment);
        ListenTo(_heard.Count + Rate);
        WaitUntil(() => _player.Current.Position > TimeSpan.FromSeconds(5.9), "it plays there");
        AssertOnly(path, moment);
    }

    [Theory]
    [MemberData(nameof(Moments))]
    public async Task A_skip_without_a_crossfade_fades_out_what_is_heard_first(Moment moment)
    {
        await SkipToAsync(moment);

        await _player.OpenAsync(_other);
        ListenUntil(() => _heard[^1] == (0, 0), "it is silent");
        ListenTo(_heard.Count + Rate);

        AssertOnly(_other);
    }

    [Fact]
    public async Task Volume_and_mute_scale_both()
    {
        await SkipIntoOverlapAsync(0.25);
        var start = _heard.Count - (Rate / 4);

        _player.SetVolume(0);
        ListenTo(_heard.Count + Cut + 48);
        Assert.Equal((0, 0), _heard[^1]);
        _player.SetVolume(0.5);
        ListenTo(start + (Rate / 2));

        AssertGains(_heard[start + (Rate / 2) - 1], 0.5 / 3, 1 / 3.0); // half of 0.5 and 1, divided by their sum
        ListenTo(start + (2 * Rate));
        AssertGains(_heard[^1], 0, 0.5);
        AssertNoClick();
    }

    [Theory]
    [InlineData(-48)]
    [InlineData(0)]
    [InlineData(48)]
    public async Task A_skip_as_an_overlap_begins_by_itself_leaves_the_file_asked_for(int frames)
    {
        await _player.OpenAsync(_old);
        Assert.Null(await _player.PrepareNextAsync(_new, Overlap));
        ListenTo(Start + frames); // the player may not know yet that the other one is heard

        await SkipAsync(_third);
        ListenTo(_heard.Count + (Rate * 2));

        AssertOnly(_third);
    }

    [Fact]
    public async Task What_follows_the_file_asked_for_waits_until_there_is_room()
    {
        await PlayIntoOverlapAsync(0.2);
        var starts = _counting.Starts;
        await _player.OpenAsync(_third, Overlap);

        var next = _player.PrepareNextAsync(_other, Overlap); // while the cut is still to come
        ListenUntilStarted(starts);
        ListenTo(_heard.Count + Rate);
        WaitUntil(() => next.IsCompleted, "it is ready");
        Assert.Null(await next);
        ListenTo(_heard.Count + (Rate * 8));

        WaitUntil(() => _player.Current.Path == _other, "it has followed");
        Assert.Equal(1, _recorder.Seen.Count(seen => seen.Snapshot.Path == _third && seen.Snapshot.JoinCount == 1 && seen.Snapshot.Position == TimeSpan.Zero));
        AssertOnly(_other);
    }

    [Fact]
    public async Task While_paused_the_file_starts_at_once_and_alone()
    {
        await PlayAsync();
        _player.Pause();
        WaitUntil(() => _player.Current.State == PlayerState.Paused, "it fades out");
        ListenUntil(() => _capture.IsFadedOut, "it is silent");
        var from = _heard.Count;

        await _player.OpenAsync(_new, Overlap);
        ListenTo(from + Rate);

        Assert.All(_heard.Skip(from), heard => Assert.Equal(0, heard.Left));
        AssertGains(_heard[from + 480], 0, 1);
        Assert.Equal(0, _counting.Starts);
    }

    [Fact]
    public async Task After_a_file_that_cannot_open_the_next_one_still_overlaps_the_one_that_plays()
    {
        await PlayAsync();
        var bad = Path.Combine(_folder, "bad.wav");
        await File.WriteAllTextAsync(bad, "not audio", TestContext.Current.CancellationToken);

        Assert.NotNull((await _player.OpenAsync(bad, Overlap)).LastError);
        await SkipAsync(_new);
        var start = _heard.Count;
        ListenTo(start + (Rate / 4));
        Assert.True(_heard[^1] is { Left: > 0, Right: > 0 }, "both are heard");
        ListenTo(start + (Rate * 2));

        AssertOnly(_new);
    }

    [Fact]
    public async Task When_nothing_can_open_what_plays_fades_out()
    {
        await PlayAsync();

        Assert.Equal(PlayerState.Stopped, (await _player.OpenAsync(_new + ".gone", Overlap)).State);
        ListenUntil(() => _heard[^1] == (0, 0), "it is silent");

        Assert.InRange(_heard.Count, Rate + (Rate / 2), Rate + (Rate / 2) + 480);
        AssertNoClick();
        WaitUntil(() => _capture.Format == default, "the output is closed");
    }

    [Fact]
    public async Task An_output_that_is_stuck_during_the_cut_is_opened_again()
    {
        await SkipIntoOverlapAsync(0.2);
        await _player.OpenAsync(_third, Overlap);

        _time.Advance(TimeSpan.FromSeconds(3)); // nothing takes the rest of the first
        await _player.HoldNextAsync();
        _heard.Clear();
        ListenTo(Rate);

        AssertOnly(_third);
    }

    // ------------------------------------------------------------------ a disk that stalls

    /// <summary>Longer than what a deck holds, so that the old file can run dry in it.</summary>
    private static readonly Crossfade LongOverlap = Overlap with { Period = TimeSpan.FromSeconds(3) };

    /// <summary>Two are heard, of which the first gives nothing more after what is in its deck. Returns where the overlap began.</summary>
    private async Task<int> StallInOverlapAsync(bool byItself, bool isStuck)
    {
        if (byItself)
        {
            await _player.OpenAsync(_long);
            Assert.Null(await _player.PrepareNextAsync(_new, LongOverlap));
            ListenTo(5 * Rate);
        }
        else
        {
            await PlayAsync();
            await _player.OpenAsync(_new, LongOverlap);
        }

        var start = _heard.Count;
        ListenTo(start + 480);
        WaitUntil(() => _player.Current.Path == _new, "the new one is the open one");
        _output.Stall(0, isStuck);
        return start;
    }

    /// <summary>Listens until the disk of the file in <paramref name="deck"/> has given all it will, but for so many frames.</summary>
    private void ListenUntilDry(int deck, int but = 0) => ListenUntil(() => _output.LeftIn(deck) <= but, "the deck is dry");

    /// <summary>Lets time pass until the crossfade no longer waits. Returns how much that took.</summary>
    private async Task<TimeSpan> PassHeldUpAsync()
    {
        ListenUntil(() => _engine.IsCrossfadeHeldUp, "the crossfade waits");
        var silent = _heard.Count;
        var step = TimeSpan.FromMilliseconds(20);
        var passed = TimeSpan.Zero;
        while (_engine.IsCrossfadeHeldUp)
        {
            Assert.True(passed < TimeSpan.FromSeconds(1), $"it still waits: {_player.Current}");
            Listen(48);
            if (_heard.Count > silent) break;
            // Twice: the player looks after each command, so once the second runs it has looked at this time.
            await _player.HoldNextAsync();
            await _player.HoldNextAsync();
            _time.Advance(step);
            passed += step;
        }

        return passed;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_skip_away_from_a_file_whose_disk_has_stalled_plays_the_new_one(bool isStuck)
    {
        await PlayAsync();
        _output.Stall(0, isStuck);
        ListenUntilDry(0);
        await SkipAsync(_new);
        var from = _heard.Count;

        var passed = await PassHeldUpAsync();
        ListenTo(from + (Rate * 2));

        Assert.InRange(passed, TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(260));
        Assert.All(_heard.Skip(from + Cut), heard => Assert.Equal(0, heard.Left));
        AssertOnly(_new);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task A_disk_that_stalls_during_an_overlap_holds_the_new_file_up_only_for_a_moment(bool byItself, bool isStuck)
    {
        await StallInOverlapAsync(byItself, isStuck);
        ListenUntilDry(0);
        var from = _heard.Count;
        var passed = await PassHeldUpAsync();
        ListenTo(from + (Rate * 2));

        Assert.InRange(passed, TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(260));
        Assert.All(_heard.Skip(from + Cut), heard => Assert.Equal(0, heard.Left));
        AssertOnly(_new);
    }

    [Fact]
    public async Task A_disk_that_is_slow_for_a_moment_does_not_end_the_overlap()
    {
        var start = await StallInOverlapAsync(byItself: false, isStuck: false);
        ListenUntilDry(0);
        ListenUntil(() => _engine.IsCrossfadeHeldUp, "the crossfade waits");
        await _player.HoldNextAsync();
        await _player.HoldNextAsync();
        _time.Advance(TimeSpan.FromMilliseconds(180));
        await _player.HoldNextAsync();
        await _player.HoldNextAsync();

        _output.LetGo();
        ListenTo(start + (Rate * 4));

        AssertOverlap(start, 3 * Rate, from: 1, heard => (heard.Left / Level, heard.Right / Level));
        AssertOnly(_new);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(150, false)] // it runs dry in the middle of the cut
    [InlineData(150, true)]
    public async Task A_skip_during_an_overlap_does_not_wait_for_a_disk_that_has_stalled(int left, bool isStuck)
    {
        await StallInOverlapAsync(byItself: false, isStuck);
        ListenUntilDry(0, left);

        await SkipAsync(_third); // no time passes
        ListenTo(_heard.Count + (Rate * 2));

        AssertOnly(_third);
    }

    [Fact]
    public async Task On_a_device_that_runs_in_real_time_a_skip_away_from_a_stalled_disk_is_heard_too()
    {
        using var device = new NullAudioOutput();
        var output = new WatchedOutput(device);
        using var engine = new AudioEngine(output, NullLogger<AudioEngine>.Instance);
        using var player = new Player(engine, NullLogger<Player>.Instance, _time);
        try
        {
            await player.OpenAsync(_long);
            output.Stall(0, isStuck: true);
            WaitUntil(() => output.LeftIn(0) == 0, "the deck is dry");

            await player.OpenAsync(_new, Overlap);
            var isHeard = SpinWait.SpinUntil(
                () =>
                {
                    _time.Advance(TimeSpan.FromMilliseconds(10));
                    Thread.Sleep(10);
                    return player.Current is { Path: var path, Position.Ticks: > 0 } && path == _new;
                },
                TimeSpan.FromSeconds(20));

            Assert.True(isHeard, $"it is not heard: {player.Current}");
        }
        finally
        {
            output.LetGo(); // else the engine waits for that disk
            _time.Run();
        }
    }

    [Fact]
    public async Task A_file_that_takes_long_to_open_is_not_taken_for_a_stuck_output()
    {
        await PlayAsync();
        await _player.OpenAsync(_other, Overlap); // it waits for the output's next read
        using var opening = new ManualResetEventSlim();
        using var mayOpen = new ManualResetEventSlim();
        _counting.Opening = () =>
        {
            opening.Set();
            Assert.True(mayOpen.Wait(TimeSpan.FromSeconds(20)));
        };

        var opened = _player.OpenAsync(_new, Overlap);
        Assert.True(opening.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken));
        _time.Advance(TimeSpan.FromSeconds(3));
        mayOpen.Set();
        await opened;
        await _player.HoldNextAsync();
        var start = _heard.Count;
        ListenTo(start + (Rate * 2));

        AssertOverlap(start, Rate, from: 1, heard => (heard.Left / Level, heard.Right / Level));
        AssertOnly(_new);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(Rate)] // it is silent by then
    public async Task After_a_file_that_cannot_open_the_next_one_may_come_later(int frames)
    {
        await PlayAsync();
        Assert.NotNull((await _player.OpenAsync(_new + ".gone", Overlap)).LastError);
        using var opening = new ManualResetEventSlim();
        using var mayOpen = new ManualResetEventSlim();
        _counting.Opening = () =>
        {
            opening.Set();
            Assert.True(mayOpen.Wait(TimeSpan.FromSeconds(20)));
        };

        var opened = _player.OpenAsync(_new, Overlap);
        Assert.True(opening.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken));
        var until = _heard.Count + frames;
        while (_heard.Count < until && !_capture.IsFadedOut) Listen(48);
        mayOpen.Set();
        await opened;
        ListenTo(_heard.Count + (Rate * 2));

        Assert.Equal(frames < Rate / 2 ? 1 : 0, _counting.Starts);
        AssertOnly(_new);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task When_the_engine_cannot_start_it_beside_the_other_it_starts_after_a_cut(bool overlaps)
    {
        if (overlaps) await SkipIntoOverlapAsync(0.2);
        else await PlayAsync();
        using var thrown = new ManualResetEventSlim();
        _counting.Starting = () =>
        {
            thrown.Set();
            throw new InvalidOperationException("broken");
        };

        Assert.Equal(_third, (await _player.OpenAsync(_third, Overlap)).Path);
        ListenThroughCut(() => thrown.IsSet, "it was tried");
        await _player.HoldNextAsync();
        ListenUntil(() => _heard[^1].Left < 0, "it is heard");
        ListenTo(_heard.Count + Rate);

        AssertOnly(_third);
    }

    [Fact]
    public async Task A_fault_before_the_file_opens_is_answered_and_leaves_what_plays()
    {
        await SkipIntoOverlapAsync(0.2);
        _counting.Ending = () => throw new InvalidOperationException("broken");

        await Assert.ThrowsAsync<InvalidOperationException>(() => _player.OpenAsync(_third, Overlap).WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken));
        ListenTo(_heard.Count + (Rate * 2));

        AssertOnly(_new);
    }

    [Fact]
    public async Task Skips_within_overlaps_go_on_by_themselves_on_a_device_that_runs_in_real_time()
    {
        using var output = new NullAudioOutput();
        using var engine = new AudioEngine(output, NullLogger<AudioEngine>.Instance);
        using var player = new Player(engine, NullLogger<Player>.Instance);
        await player.OpenAsync(_long);

        for (var i = 0; i < 6; i++)
        {
            var file = i % 2 == 0 ? _new : _third;
            await player.OpenAsync(file, Overlap);
            var isHeard = SpinWait.SpinUntil(() => player.Current.Path == file && player.Current.Position > TimeSpan.Zero, TimeSpan.FromSeconds(20));
            Assert.True(isHeard, $"skip {i} is not heard: {player.Current}");
        }

        Assert.Equal(PlayerState.Playing, player.Current.State);
    }

    [Theory]
    [MemberData(nameof(Moments))]
    public async Task Dispose_answers_and_closes_everything_at_any_moment(Moment moment)
    {
        await SkipToAsync(moment);
        var last = _player.OpenAsync(_other, Overlap);
        _time.Run(); // closing waits for a cut that nobody takes

        _player.Dispose();

        await last.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        foreach (var path in Directory.GetFiles(_folder)) File.Delete(path);
    }
}
