using Kitara.Audio;
using Kitara.Audio.Tests;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Playback.Tests;

/// <summary>The player with a file that is to follow the open one by itself: what is heard frame by frame, and what it raises.</summary>
public sealed class JoinTests : FadeTestBase, IClassFixture<FadeTestBase.Files>
{
    private const int Brief = Files.BriefFrames;

    private readonly SnapshotRecorder _recorder;

    public JoinTests(Files files) : base(files) => _recorder = new SnapshotRecorder(_player);

    private string Next => _files.Paths[1];

    /// <summary>Plays the brief file up to <paramref name="frames"/>, with the second of the others ready to follow it.</summary>
    private async Task PlayBriefWithNextAsync(int frames)
    {
        await PlayBriefAsync(0);
        Assert.Null(await _player.PrepareNextAsync(Next));
        if (frames > 0) ListenUntil(() => _heard.Count >= frames, "the time is over", step: 48);
        Assert.Equal(frames, _heard.Count);
    }

    /// <summary>All of the brief file was heard, and then the next one from its first frame.</summary>
    private void AssertJoined()
    {
        Assert.All(_heard.Take(Brief), heard => Assert.Equal(0, heard.File));
        Assert.All(_heard.Skip(Brief).TakeWhile(heard => heard.Gain > 0), heard => Assert.Equal(1, heard.File));
        Assert.Equal((1, 0), (_heard[Brief].File, _heard[Brief].Frame));
        Assert.DoesNotContain(_recorder.Seen, seen => seen.Snapshot.HasEnded);
    }

    [Fact]
    public async Task The_next_file_follows_without_a_gap_and_is_the_open_one_from_then_on()
    {
        await PlayBriefWithNextAsync(0);
        var before = _player.Current;

        ListenUntil(() => _heard.Count >= Brief + 4800, "it is heard"); // not until the player says so, which can be late: it would play on
        WaitUntil(() => _player.Current.Path == Next, "it follows");

        AssertJoined();
        var joined = _recorder.Seen.Select(seen => seen.Snapshot).First(snapshot => snapshot.Path == Next);
        Assert.Equal((PlayerState.Playing, TimeSpan.FromSeconds(30), before.OpenId + 1), (joined.State, joined.Duration, joined.OpenId));
        Assert.InRange(joined.Position, TimeSpan.Zero, TimeSpan.FromSeconds(1));
        Assert.All(_recorder.Seen, seen => Assert.Equal(PlayerState.Playing, seen.Snapshot.State));
    }

    [Fact]
    public async Task A_pause_just_before_the_join_fades_across_it_and_play_goes_on_in_the_next_file()
    {
        await PlayBriefWithNextAsync(Brief - 2400);

        _player.Pause();
        WaitUntil(() => _player.Current.State == PlayerState.Paused, "it is paused");
        var fade = ListenToSilence();

        AssertJoined();
        AssertFallsAsTheCurve(fade);
        WaitUntil(() => _player.Current is { State: PlayerState.Paused } now && now.Path == Next && FrameAt(now.Position) == _heard.Count - Brief, "it is paused in the next file");

        _player.Play();
        ListenUntil(() => _last is { File: 1, Gain: 1 }, "it plays again");
    }

    [Fact]
    public async Task A_stop_just_before_the_join_ends_with_the_file()
    {
        await PlayBriefWithNextAsync(Brief - 2400);

        Do(player => player.Stop(), PlayerState.Stopped);

        WaitUntil(() => !_engine.HasJoined && Listen(480).Length == 0, "nothing is left");
        Assert.All(_heard, heard => Assert.NotEqual(1, heard.File));
        Assert.Equal(_files.Brief, _player.Current.Path);
    }

    [Fact]
    public async Task What_is_asked_right_after_the_join_is_about_the_next_file()
    {
        await PlayBriefWithNextAsync(0);
        using (WhileThePlayerWaits())
        {
            _player.Seek(TimeSpan.FromSeconds(10)); // before it hears of the join
            ListenUntil(() => _last.File == 1, "it has joined", step: 48);
        }

        WaitUntil(() => _player.Current is { Position.TotalSeconds: >= 10 } now && now.Path == Next, "it is at the new place");
        ListenUntil(() => _last is { File: 1, Gain: 1 } && _last.Frame >= FrameAt(TimeSpan.FromSeconds(10)), "it plays there");
        Assert.DoesNotContain(_recorder.Seen, seen => seen.Snapshot.HasEnded);
    }

    [Fact]
    public async Task Another_file_opened_just_before_the_join_replaces_both()
    {
        await PlayBriefWithNextAsync(Brief - 2400);

        await _player.OpenAsync(_files.Paths[2]);

        ListenUntil(() => _last.File == 2, "the other plays");
        Assert.All(_heard, heard => Assert.NotEqual(1, heard.File));
    }

    [Fact]
    public async Task While_the_next_file_is_held_the_player_waits_at_the_end()
    {
        await PlayBriefWithNextAsync(0);
        Assert.Equal(_files.Brief, (await _player.HoldNextAsync()).Path);

        ListenUntil(() => _engine.HasEnded, "the file has ended");
        Assert.Equal((PlayerState.Playing, _files.Brief), ((await _player.HoldNextAsync()).State, _player.Current.Path));
        Assert.Equal(Brief, _heard.Count);

        _player.LetNextStart();
        ListenUntil(() => _last.File == 1, "it goes on");
        AssertJoined();
    }

    [Fact]
    public async Task Without_the_next_file_the_player_stops_at_the_end_of_the_open_one()
    {
        await PlayBriefWithNextAsync(0);
        await _player.HoldNextAsync();
        ListenUntil(() => _engine.HasEnded, "the file has ended");

        _player.DiscardNext();

        Assert.Equal((PlayerState.Stopped, _files.Brief), (_recorder.WaitFor(snapshot => snapshot.HasEnded).State, _player.Current.Path));
        Assert.Equal(Brief, _heard.Count);
    }

    [Fact]
    public async Task Once_the_next_file_plays_holding_says_so_and_discarding_does_nothing()
    {
        await PlayBriefWithNextAsync(0);
        using (WhileThePlayerWaits()) ListenUntil(() => _last.File == 1, "it has joined", step: 48);

        Assert.Equal((PlayerState.Playing, Next), ((await _player.HoldNextAsync()).State, _player.Current.Path));
        _player.DiscardNext();

        Assert.Equal(Next, (await _player.HoldNextAsync()).Path);
        Listen(4800);
        AssertJoined();
    }

    [Fact]
    public async Task A_seek_near_the_end_and_back_starts_the_next_file_once_and_after_the_end()
    {
        await PlayFileAsync(2);
        Assert.Null(await _player.PrepareNextAsync(_files.Paths[0]));
        foreach (var second in new[] { 29.95, 20, 29.99, 29 })
        {
            _player.Seek(TimeSpan.FromSeconds(second));
            WaitUntil(() => _player.Current.Position.TotalSeconds == second, "it is there");
            ListenToSilence(); // the cut
            ListenUntil(() => _last is { File: 2, Gain: 1 }, "it plays there", step: 48);
        }

        var period = new float[480 * 2];
        var tail = new List<(int File, int Frame)>();
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (tail.Count == 0 || tail[^1].File == 2)
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out");
            var got = _capture.Drain(period);
            for (var i = 0; i < got; i++) tail.Add((Files.FileOf(period[i * 2], period[(i * 2) + 1]), Files.FrameOf(period[i * 2], period[(i * 2) + 1])));
            if (got == 0) Thread.Sleep(1);
        }

        var last = tail.FindLastIndex(heard => heard.File == 2);
        Assert.Equal(((30 * Rate) - 1) % Files.Period, tail[last].Frame);
        Assert.Equal((0, 0), tail[last + 1]);
        Assert.InRange(last, (Rate / 2) + 1, Rate); // most of the last second
        WaitUntil(() => _player.Current.Path == _files.Paths[0], "it is the open one");
        Assert.Equal(2, _recorder.Seen.Select(seen => seen.Snapshot.OpenId).Distinct().Count());
    }

    [Fact]
    public async Task A_next_file_that_cannot_open_says_why_and_the_open_one_ends()
    {
        await PlayBriefAsync(0);

        var error = await _player.PrepareNextAsync(_files.Brief + ".gone");

        Assert.Equal((AudioError.UnreadableFile, _files.Brief + ".gone"), (error!.Error, error.Path));
        ListenUntil(() => _player.Current.HasEnded, "it has ended");
        Assert.Equal(Brief, _heard.Count);
    }

    [Fact]
    public async Task A_next_file_asked_for_during_a_skip_waits_for_the_other_and_can_be_discarded_before_that()
    {
        await PlayAsync(0.1);
        await _player.OpenAsync(_files.Paths[1]); // still fading out

        var discarded = _player.PrepareNextAsync(_files.Paths[2]);
        var next = _player.PrepareNextAsync(_files.Paths[2]);

        Assert.Null(await discarded);
        ListenToSilence();
        ListenUntil(() => _last.File == 1, "the other plays");
        Assert.Null(await next);
        Assert.Equal(_files.Paths[1], _player.Current.Path);
    }

    /// <summary>What was found out about the old file reaches the player when that already counts the next one as heard.</summary>
    [Fact]
    public async Task A_failure_of_the_old_file_just_as_the_next_takes_over_is_not_taken_for_that_ones()
    {
        await PlayBriefWithNextAsync(0);
        _breaking.Following = () => _breaking.BreakFile(_files.Brief);

        ListenUntil(() => _heard.Count >= Brief + 4800, "the next is heard");
        WaitUntil(() => _player.Current.Path == Next, "it is the open one");
        await _player.HoldNextAsync(); // behind the failure
        Assert.Equal((PlayerState.Playing, Next, null), (_player.Current.State, _player.Current.Path, _player.Current.LastError));

        _breaking.BreakFile(Next);
        WaitUntil(() => _player.Current.State == PlayerState.Stopped, "it stops when that one fails");
        Assert.Equal((AudioError.CorruptFile, Next), (_player.Current.LastError!.Error, _player.Current.LastError.Path));
    }

    [Fact]
    public async Task A_failed_output_fails_the_file_that_is_heard_also_right_after_the_join()
    {
        await PlayBriefWithNextAsync(0);
        using (WhileThePlayerWaits())
        {
            ListenUntil(() => _last.File == 1, "it has joined", step: 48);
            _breaking.Break(AudioError.OutputFailed); // before the player hears of the join
        }

        WaitUntil(() => _breaking.Moves == 1, "it is opened once more");
        Assert.Equal((PlayerState.Playing, Next), (_player.Current.State, _player.Current.Path));
        _breaking.BreakUntil(AudioError.OutputFailed, () => _player.Current.State == PlayerState.Stopped);
        var failed = _player.Current;
        Assert.Equal((PlayerState.Stopped, AudioError.OutputFailed, Next), (failed.State, failed.LastError!.Error, failed.LastError.Path));
    }

    /// <summary>Has the open file's length found just as the player goes on to the next one, and it alone knows of that.</summary>
    private sealed class LateLengthEngine(IAudioEngine inner, string open) : ForwardingEngine(inner)
    {
        public override event EventHandler<AudioFileInfo>? DurationChanged;

        public override AudioFileInfo? FollowJoin()
        {
            DurationChanged?.Invoke(this, new AudioFileInfo(open, "", Rate, 2, TimeSpan.FromSeconds(7)));
            return base.FollowJoin();
        }
    }

    [Fact]
    public async Task A_length_found_for_the_old_file_just_as_the_next_takes_over_is_not_taken_for_that_ones()
    {
        using var player = new Player(new LateLengthEngine(_engine, _files.Brief), NullLogger<Player>.Instance);
        using var recorder = new SnapshotRecorder(player);
        await player.OpenAsync(_files.Brief);
        _endsAt = Brief - 1;
        Assert.Null(await player.PrepareNextAsync(Next));

        ListenUntil(() => player.Current.Path == Next, "it follows");
        await player.HoldNextAsync(); // behind the length

        Assert.All(recorder.Seen.Where(seen => seen.Snapshot.Path == Next), seen => Assert.Equal(TimeSpan.FromSeconds(30), seen.Snapshot.Duration));
    }

    /// <summary>Cannot say whether the next file has started.</summary>
    private sealed class NoHoldEngine(IAudioEngine inner) : ForwardingEngine(inner)
    {
        public override bool HoldJoin() => throw new InvalidOperationException("It cannot be held.");
    }

    /// <summary>Now Playing's thread waits for the answer, without a limit.</summary>
    [Fact]
    public async Task Holding_the_next_file_answers_also_when_the_engine_fails()
    {
        using var player = new Player(new NoHoldEngine(_engine), NullLogger<Player>.Instance);

        var held = player.HoldNextAsync();

        Assert.Equal(PlayerState.NoFile, (await held.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)).State);
    }

    /// <summary>Holds the player's thread, so all it is asked or told waits, until disposed.</summary>
    private Waiting WhileThePlayerWaits() => new(this);

    private sealed class Waiting : IDisposable
    {
        private readonly ManualResetEventSlim _release = new();

        public Waiting(JoinTests test)
        {
            var player = test._player;
            using var waits = new ManualResetEventSlim();
            void Wait(object? sender, PlayerSnapshot snapshot)
            {
                player.Changed -= Wait;
                waits.Set();
                _release.Wait(TimeSpan.FromSeconds(20));
            }

            player.Changed += Wait;
            // Until it raises its next position.
            test.ListenUntil(() => waits.Wait(10, TestContext.Current.CancellationToken), "the player waits", step: 48);
            Assert.True(test._heard.Count < Brief);
        }

        public void Dispose() => _release.Set();
    }

    // ------------------------------------------------------------------ a slow disk

    /// <summary>Opens a next file only once it is let.</summary>
    private sealed class SlowEngine(IAudioEngine inner) : ForwardingEngine(inner)
    {
        public TaskCompletionSource Opens { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async Task<AudioOpenResult> PrepareNextAsync(string path, IFileEqualiser? equaliser)
        {
            var opened = await base.PrepareNextAsync(path, equaliser);
            await Opens.Task;
            return opened;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_next_file_that_opens_too_late_starts_late_and_whole(bool paused)
    {
        var slow = new SlowEngine(_engine);
        using var player = new Player(slow, NullLogger<Player>.Instance);
        using var recorder = new SnapshotRecorder(player);
        await player.OpenAsync(_files.Brief);
        _endsAt = Brief - 1;
        var ready = player.PrepareNextAsync(Next);
        ListenUntil(() => _engine.HasEnded, "the file has ended");
        if (paused)
        {
            player.Pause();
            recorder.WaitFor(snapshot => snapshot.State == PlayerState.Paused);
        }

        slow.Opens.SetResult();
        Assert.Null(await ready);
        if (paused)
        {
            Assert.Empty(Listen(4800)); // nor in what would be left of a fade
            Assert.Equal(PlayerState.Paused, player.Current.State);
            player.Play();
        }

        ListenUntil(() => player.Current.Path == Next && _last is { File: 1, Gain: 1 }, "the next plays");
        Assert.Equal((1, 0), _heard.Where(heard => heard.File == 1).Select(heard => (heard.File, heard.Frame)).First());
        Assert.DoesNotContain(recorder.Seen, seen => seen.Snapshot.HasEnded);
    }

    [Fact]
    public async Task A_next_file_that_fails_after_the_end_lets_the_open_one_end()
    {
        var slow = new SlowEngine(_engine);
        using var player = new Player(slow, NullLogger<Player>.Instance);
        await player.OpenAsync(_files.Brief);
        _endsAt = Brief - 1;
        var ready = player.PrepareNextAsync(_files.Brief + ".gone");
        ListenUntil(() => _engine.HasEnded, "the file has ended");
        Assert.Equal(PlayerState.Playing, player.Current.State);

        slow.Opens.SetResult();

        Assert.NotNull(await ready);
        WaitUntil(() => player.Current.HasEnded, "it has ended");
    }
}
