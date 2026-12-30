using System.Reflection;
using Kitara.Audio;
using Kitara.Audio.Tests;
using Kitara.Fields;
using Kitara.Library;
using Kitara.Tags.Tests;
using Microsoft.Extensions.Logging;

namespace Kitara.Playback.Tests;

/// <summary>Whatever throws below Now Playing, who waits for a command hears from it, and playback goes on.</summary>
public sealed class NowPlayingFaultTests : NowPlayingTestBase
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    private readonly ListLogger<NowPlaying> _log = new();

    /// <summary>The Library, whose Fields cannot be read while <see cref="Throws"/>.</summary>
    public class FaultyLibrary : DispatchProxy
    {
        private ILibrary _inner = null!;

        public volatile bool Throws;

        public static ILibrary Over(ILibrary inner)
        {
            var library = Create<ILibrary, FaultyLibrary>();
            ((FaultyLibrary)library)._inner = inner;
            return library;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            Throws && targetMethod!.Name == nameof(ILibrary.ReadFieldsAsync) ? throw new IOException("It cannot be read.") : targetMethod!.Invoke(_inner, args);
    }

    private async Task<TrackId[]> AddAsync(string titles)
    {
        foreach (var title in titles) TaggedMedia.Mp3(_music, title + ".mp3", new TestTags(Title: title.ToString(), Artist: "Artist", Album: "Album"));
        await ScanAsync();
        return [.. titles.Select(title => _tracks[title.ToString()])];
    }

    private static string? NameOf(NowPlayingSnapshot snapshot) => Path.GetFileNameWithoutExtension(snapshot.Playing?.Entry.Path);

    private void AssertLogged() => Assert.Contains(_log.Entries, entry => entry.Level == LogLevel.Error);

    /// <summary>B starts by itself just before a command, and something about that throws.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_command_runs_whatever_the_start_of_the_next_entry_before_it_does(bool cannotRead)
    {
        var tracks = await AddAsync("ABC");
        using var player = new ScriptedPlayer();
        var library = FaultyLibrary.Over(_library);
        using var nowPlaying = new NowPlaying(player, library, _log, new Random(1));
        await nowPlaying.PlayNowAsync(tracks, 0);
        player.Seek(TimeSpan.FromSeconds(99));
        await SettleAsync(player, nowPlaying);
        Assert.Equal(Mp3("B"), player.Next);
        var fails = !cannotRead;
        nowPlaying.Changed += (_, snapshot) =>
        {
            if (!fails || NameOf(snapshot) != "B") return;
            fails = false;
            throw new InvalidOperationException("It cannot hear this.");
        };
        ((FaultyLibrary)library).Throws = cannotRead;
        player.EndAtHold(after: false);

        await nowPlaying.QueueLastAsync([tracks[0]]).WaitAsync(Limit, TestContext.Current.CancellationToken);

        AssertLogged();
        Assert.Equal(("B", 4), (NameOf(nowPlaying.Current), nowPlaying.Current.Entries.Count));
        ((FaultyLibrary)library).Throws = false;
        nowPlaying.Next();
        await nowPlaying.QueueLastAsync([]).WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal("C", NameOf(nowPlaying.Current));
        nowPlaying.Stop();
        await nowPlaying.QueueLastAsync([]).WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(PlayerState.Stopped, player.Current.State);
    }

    /// <summary>What follows is held by a command, and then it cannot be found out any more what that is.</summary>
    [Fact]
    public async Task A_next_entry_that_cannot_be_checked_is_not_held_for_ever()
    {
        var tracks = await AddAsync("AB");
        SetField(FieldCode.FileDuration, TimeSpan.FromSeconds(100).Ticks, "A", "B"); // as the scripted player says
        using var player = new ScriptedPlayer();
        var library = FaultyLibrary.Over(_library);
        using var nowPlaying = new NowPlaying(player, library, _log, new Random(1));
        nowPlaying.SetCrossfade(new CrossfadeSettings(TimeSpan.FromSeconds(5), TimeSpan.Zero, ExceptAlbums: false, WhenSkipping: false));
        await nowPlaying.PlayNowAsync(tracks, 0);
        player.Seek(TimeSpan.FromSeconds(95));
        await SettleAsync(player, nowPlaying);
        Assert.Equal(Mp3("B"), player.Next);

        ((FaultyLibrary)library).Throws = true;
        nowPlaying.SetCrossfade(new CrossfadeSettings(TimeSpan.FromSeconds(4), TimeSpan.Zero, ExceptAlbums: false, WhenSkipping: false));
        await nowPlaying.QueueLastAsync([]).WaitAsync(Limit, TestContext.Current.CancellationToken);

        AssertLogged();
        await SettleAsync(player, nowPlaying);
        ((FaultyLibrary)library).Throws = false;
        player.End();
        await SettleAsync(player, nowPlaying);
        Assert.Equal((PlayerState.Playing, "B"), (nowPlaying.Current.State, NameOf(nowPlaying.Current)));
    }

    [Fact]
    public async Task A_skip_whose_fields_cannot_be_read_goes_on_without_a_crossfade()
    {
        var tracks = await AddAsync("AB");
        using var player = new ScriptedPlayer();
        var overlaps = new List<Crossfade?>();
        player.Replacing += (_, overlap) => overlaps.Add(overlap);
        var library = FaultyLibrary.Over(_library);
        using var nowPlaying = new NowPlaying(player, library, _log, new Random(1));
        nowPlaying.SetCrossfade(new CrossfadeSettings(TimeSpan.FromSeconds(5), TimeSpan.Zero, ExceptAlbums: false, WhenSkipping: true));
        await nowPlaying.PlayNowAsync(tracks, 0);

        ((FaultyLibrary)library).Throws = true;
        nowPlaying.Next();
        await SettleAsync(player, nowPlaying);

        Assert.Equal((PlayerState.Playing, "B"), (nowPlaying.Current.State, NameOf(nowPlaying.Current)));
        Assert.Equal([null], overlaps);
        AssertLogged();
    }

    /// <summary>Waits until all that was asked has run, and what follows may start by itself again: a command keeps it from that, until a moment after it has run.</summary>
    private static async Task SettleAsync(ScriptedPlayer player, NowPlaying nowPlaying)
    {
        for (var i = 0; i < 2; i++) await nowPlaying.QueueLastAsync([]).WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.True(SpinWait.SpinUntil(() => !player.IsNextHeld, Limit), "what follows is no longer held");
    }

    private int Errors => _log.Entries.Count(entry => entry.Level == LogLevel.Error);

    /// <summary>What plays goes on from one position to the next, and each is raised.</summary>
    private static async Task PlayFromToAsync(ScriptedPlayer player, NowPlaying nowPlaying, int from, int to)
    {
        for (var second = from; second <= to; second++)
        {
            player.Seek(TimeSpan.FromSeconds(second));
            await SettleAsync(player, nowPlaying);
        }
    }

    [Theory]
    [InlineData(RepeatMode.Off, "B")]
    [InlineData(RepeatMode.One, "A")]
    public async Task Fields_that_cannot_be_read_for_a_crossfade_give_a_join_without_one_and_one_error(RepeatMode repeat, string next)
    {
        var tracks = await AddAsync("ABC");
        SetField(FieldCode.FileDuration, TimeSpan.FromSeconds(100).Ticks, "A", "B", "C"); // as the scripted player says
        using var player = new ScriptedPlayer();
        var library = FaultyLibrary.Over(_library);
        using var nowPlaying = new NowPlaying(player, library, _log, new Random(1));
        nowPlaying.SetCrossfade(new CrossfadeSettings(TimeSpan.FromSeconds(5), TimeSpan.Zero, ExceptAlbums: false, WhenSkipping: false));
        nowPlaying.SetRepeat(repeat);
        await nowPlaying.PlayNowAsync(tracks, 0);

        ((FaultyLibrary)library).Throws = true;
        await PlayFromToAsync(player, nowPlaying, 90, 99);

        Assert.Equal((Mp3(next), null, 1), (player.Next, player.NextOverlaps, Errors));
        ((FaultyLibrary)library).Throws = false;
        player.End();
        await SettleAsync(player, nowPlaying);
        Assert.Equal((PlayerState.Playing, next, 1), (nowPlaying.Current.State, NameOf(nowPlaying.Current), Errors));

        await PlayFromToAsync(player, nowPlaying, 90, 92);
        Assert.Equal(TimeSpan.FromSeconds(5), player.NextOverlaps?.Period);
    }

    [Fact]
    public async Task An_entry_whose_fields_cannot_be_read_still_starts_after_the_end()
    {
        var tracks = await AddAsync("AB");
        using var player = new ScriptedPlayer();
        var library = FaultyLibrary.Over(_library);
        using var nowPlaying = new NowPlaying(player, library, _log, new Random(1));
        await nowPlaying.PlayNowAsync(tracks, 0);
        ((FaultyLibrary)library).Throws = true;

        player.End(); // nothing is prepared yet
        await SettleAsync(player, nowPlaying);

        Assert.Equal((PlayerState.Playing, "B", 1), (nowPlaying.Current.State, NameOf(nowPlaying.Current), Errors));
        Assert.Equal((PlayerState.Playing, Mp3("B")), (player.Current.State, player.Current.Path));
    }

    [Fact]
    public async Task A_random_order_whose_fields_cannot_be_read_still_plays_everything()
    {
        var tracks = await AddAsync("ABC");
        using var player = new ScriptedPlayer();
        var library = FaultyLibrary.Over(_library);
        using var nowPlaying = new NowPlaying(player, library, _log, new Random(1));
        nowPlaying.SetShuffleSettings(new ShuffleSettings(ShuffleBy.Album));
        nowPlaying.SetRepeat(RepeatMode.All);
        await nowPlaying.PlayNowAsync(tracks, 0);

        ((FaultyLibrary)library).Throws = true;
        nowPlaying.SetShuffle(true);
        var played = new List<string?>();
        for (var i = 0; i < 6; i++)
        {
            await PlayFromToAsync(player, nowPlaying, 10, 10);
            played.Add(NameOf(nowPlaying.Current));
            var errors = Errors;
            await PlayFromToAsync(player, nowPlaying, 11, 15);
            Assert.Equal(errors, Errors);
            Assert.Equal((PlayerState.Playing, player.Current.Path), (nowPlaying.Current.State, nowPlaying.Current.Playing?.Entry.Path));
            player.End();
        }

        Assert.Equal(["A", "B", "C"], played.Take(3).Order());
        Assert.Equal(["A", "B", "C"], played.Skip(3).Order());
    }

    /// <summary>Nothing can be started at the end, and why not is unexpected.</summary>
    [Fact]
    public async Task When_going_on_fails_playback_has_stopped_and_the_next_command_works()
    {
        var tracks = await AddAsync("AB");
        using var player = new ScriptedPlayer();
        using var nowPlaying = new NowPlaying(player, _library, _log, new Random(1));
        await nowPlaying.PlayNowAsync(tracks, 0);
        player.OpenThrows = new InvalidOperationException("It is broken.");

        player.End();
        await SettleAsync(player, nowPlaying);

        Assert.Equal((PlayerState.Stopped, "A", 1), (nowPlaying.Current.State, NameOf(nowPlaying.Current), Errors));
        player.OpenThrows = null;
        nowPlaying.Next();
        await SettleAsync(player, nowPlaying);
        Assert.Equal((PlayerState.Playing, "B"), (nowPlaying.Current.State, NameOf(nowPlaying.Current)));
    }

    [Theory]
    [InlineData(FaultyEngine.Fault.Prepare)]
    [InlineData(FaultyEngine.Fault.PrepareLater)]
    [InlineData(FaultyEngine.Fault.Join)]
    [InlineData(FaultyEngine.Fault.Follow)]
    public async Task Playback_goes_on_by_itself_when_the_engine_cannot_take_the_next_file(object fault)
    {
        var tracks = await AddAsync("ABC");
        var engine = new FaultyEngine(_engine) { Throws = (FaultyEngine.Fault)fault };
        var log = new ListLogger<Player>();
        bool IsBroken() => log.Entries.Any(entry => entry.Level == LogLevel.Error);
        using var player = new Player(engine, log);
        using var nowPlaying = new NowPlaying(player, _library, _log, new Random(1));
        using var recorder = new NowPlayingRecorder(nowPlaying);
        await nowPlaying.PlayNowAsync(tracks, 0);
        // Else the first Track can be over before the next is prepared: B then opens after its end, and nothing is broken.
        Assert.True(
            SpinWait.SpinUntil(() => IsBroken() || (engine.Throws == FaultyEngine.Fault.Follow && Volatile.Read(ref engine.Joinable) > 0), TimeSpan.FromSeconds(20)),
            "the next Track is prepared");

        _capture.PlayOut(() => nowPlaying.Current is { State: PlayerState.Stopped } now && NameOf(now) == "C", "the list has ended", () => $"{player.Current}; {nowPlaying.Current.State} {NameOf(nowPlaying.Current)}");

        Assert.Equal(["A", "B", "C"], recorder.Seen.Select(seen => NameOf(seen.Snapshot)).OfType<string>().Distinct());
        Assert.True(IsBroken());
        Assert.DoesNotContain(_log.Entries, entry => entry.Level == LogLevel.Error);
    }
}
