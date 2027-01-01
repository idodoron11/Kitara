using Kitara.Audio;
using Kitara.Audio.Tests;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Playback.Tests;

/// <summary>An engine that throws where it never should.</summary>
internal sealed class FaultyEngine(IAudioEngine inner) : ForwardingEngine(inner)
{
    public enum Fault { None, Prepare, PrepareLater, Join, Follow, Hold, Open, Close }

    /// <summary>What throws, from now on.</summary>
    public volatile Fault Throws;

    /// <summary>How often a prepared file was let start by itself.</summary>
    public int Joinable;

    private void Check(Fault fault)
    {
        if (Throws == fault) throw new InvalidOperationException($"{fault} is broken.");
    }

    public override AudioOpenResult Open(string path, IFileEqualiser? equaliser)
    {
        Check(Fault.Open);
        return base.Open(path, equaliser);
    }

    public override Task<AudioOpenResult> PrepareNextAsync(string path, IFileEqualiser? equaliser)
    {
        Check(Fault.Prepare);
        return Throws == Fault.PrepareLater ? FailLaterAsync() : base.PrepareNextAsync(path, equaliser);
    }

    private static async Task<AudioOpenResult> FailLaterAsync()
    {
        await Task.Yield();
        throw new InvalidOperationException("It is broken.");
    }

    public override void JoinPrepared(Crossfade? crossfade)
    {
        Check(Fault.Join);
        base.JoinPrepared(crossfade);
        Interlocked.Increment(ref Joinable);
    }

    public override AudioFileInfo? FollowJoin()
    {
        Check(Fault.Follow);
        return base.FollowJoin();
    }

    public override bool HoldJoin()
    {
        Check(Fault.Hold);
        return base.HoldJoin();
    }

    public override void Close()
    {
        Check(Fault.Close);
        base.Close();
    }
}

/// <summary>Whatever the engine throws, who waits for the player hears from it, and it goes on.</summary>
public sealed class PlayerFaultTests : FadeTestBase
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    private readonly FaultyEngine _faulty;
    private readonly ListLogger<Player> _log = new();
    private readonly Player _tested;

    public PlayerFaultTests(Files files) : base(files)
    {
        _faulty = new FaultyEngine(_engine);
        _tested = new Player(_faulty, _log);
    }

    public override void Dispose()
    {
        _faulty.Throws = FaultyEngine.Fault.None;
        _tested.Dispose();
        base.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private void AssertLogged() => Assert.Contains(_log.Entries, entry => entry.Level == LogLevel.Error);

    private async Task PlayBriefOnTestedAsync()
    {
        await _tested.OpenAsync(_files.Brief);
        _endsAt = Files.BriefFrames - 1;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_next_file_that_started_and_cannot_be_followed_holds_up_no_command(bool holds)
    {
        await PlayBriefOnTestedAsync();
        Assert.Null(await _tested.PrepareNextAsync(_files.Paths[1]));
        _faulty.Throws = FaultyEngine.Fault.Follow;
        ListenUntil(() => _engine.HasJoined || _tested.Current.LastError is not null, "the next has started");

        if (holds) await _tested.HoldNextAsync().WaitAsync(Limit, Token);
        var opened = await _tested.OpenAsync(_files.Paths[2]).WaitAsync(Limit, Token);

        Assert.Equal((PlayerState.Playing, _files.Paths[2]), (opened.State, opened.Path));
        AssertLogged();
        _tested.Pause();
        Assert.Equal(PlayerState.Paused, (await _tested.HoldNextAsync().WaitAsync(Limit, Token)).State);
        _tested.Stop();
        Assert.Equal(PlayerState.Stopped, (await _tested.HoldNextAsync().WaitAsync(Limit, Token)).State);
    }

    [Theory]
    [InlineData(FaultyEngine.Fault.Prepare)]
    [InlineData(FaultyEngine.Fault.PrepareLater)]
    [InlineData(FaultyEngine.Fault.Join)]
    public async Task Preparing_the_next_file_answers_and_the_open_one_ends(object fault)
    {
        await PlayBriefOnTestedAsync();
        _faulty.Throws = (FaultyEngine.Fault)fault;

        var error = await _tested.PrepareNextAsync(_files.Paths[1]).WaitAsync(Limit, Token);
        AssertLogged();
        Assert.Equal(_files.Paths[1], error!.Path);
        ListenUntil(() => _tested.Current.HasEnded, "it has ended");
        Assert.Equal(Files.BriefFrames, _heard.Count);
    }

    [Fact]
    public async Task A_next_file_that_cannot_start_any_more_when_it_is_let_does_not_keep_the_open_one_from_ending()
    {
        await PlayBriefOnTestedAsync();
        Assert.Null(await _tested.PrepareNextAsync(_files.Paths[1]));
        await _tested.HoldNextAsync();
        _faulty.Throws = FaultyEngine.Fault.Join;

        _tested.LetNextStart();

        ListenUntil(() => _tested.Current.HasEnded, "it has ended");
        AssertLogged();
    }

    [Fact]
    public async Task Another_next_file_and_a_stop_work_also_when_the_next_file_cannot_be_held()
    {
        await PlayBriefOnTestedAsync();
        Assert.Null(await _tested.PrepareNextAsync(_files.Paths[1]));
        _faulty.Throws = FaultyEngine.Fault.Hold;

        await _tested.PrepareNextAsync(_files.Paths[2]).WaitAsync(Limit, Token);
        AssertLogged();
        _tested.Stop();

        Assert.Equal(PlayerState.Stopped, (await _tested.HoldNextAsync().WaitAsync(Limit, Token)).State);
    }

    [Fact]
    public async Task An_open_that_throws_says_so_and_the_player_goes_on()
    {
        _faulty.Throws = FaultyEngine.Fault.Open;
        await Assert.ThrowsAsync<InvalidOperationException>(() => _tested.OpenAsync(_files.Paths[0]).WaitAsync(Limit, Token));
        AssertLogged();

        _faulty.Throws = FaultyEngine.Fault.None;
        Assert.Equal(PlayerState.Playing, (await _tested.OpenAsync(_files.Paths[0]).WaitAsync(Limit, Token)).State);
    }

    /// <summary>Its next files never open.</summary>
    private sealed class EndlessEngine(IAudioEngine inner) : ForwardingEngine(inner)
    {
        public override Task<AudioOpenResult> PrepareNextAsync(string path, IFileEqualiser? equaliser) => new TaskCompletionSource<AudioOpenResult>().Task;
    }

    [Fact]
    public async Task Dispose_answers_everything_that_still_waits()
    {
        var player = new Player(new EndlessEngine(_engine), NullLogger<Player>.Instance);
        await player.OpenAsync(_files.Paths[0]);
        using var waits = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        player.Changed += (_, _) =>
        {
            waits.Set();
            release.Wait(Limit);
        };
        player.Pause();
        Assert.True(waits.Wait(Limit, Token));

        Task[] asked = [player.HoldNextAsync(), player.PrepareNextAsync(_files.Paths[1]), player.OpenPausedAsync(_files.Paths[2], TimeSpan.Zero), player.OpenAsync(_files.Paths[0]), player.PrepareNextAsync(_files.Paths[1])];
        var disposed = Task.Run(player.Dispose, Token);
        release.Set();

        await disposed.WaitAsync(Limit, Token);
        await Task.WhenAll(asked).WaitAsync(Limit, Token);
    }

    [Fact]
    public async Task What_fails_while_closing_is_logged()
    {
        await PlayBriefOnTestedAsync();
        _faulty.Throws = FaultyEngine.Fault.Close;

        _tested.Dispose();

        AssertLogged();
    }
}
