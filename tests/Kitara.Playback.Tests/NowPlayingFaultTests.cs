using System.Reflection;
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
        await nowPlaying.QueueLastAsync([]);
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
        nowPlaying.SetCrossfade(new CrossfadeSettings(TimeSpan.FromSeconds(5), TimeSpan.Zero, false));
        await nowPlaying.PlayNowAsync(tracks, 0);
        player.Seek(TimeSpan.FromSeconds(95));
        await nowPlaying.QueueLastAsync([]);
        Assert.Equal(Mp3("B"), player.Next);

        ((FaultyLibrary)library).Throws = true;
        nowPlaying.SetCrossfade(new CrossfadeSettings(TimeSpan.FromSeconds(4), TimeSpan.Zero, false));
        await nowPlaying.QueueLastAsync([]).WaitAsync(Limit, TestContext.Current.CancellationToken);

        AssertLogged();
        await nowPlaying.QueueLastAsync([]).WaitAsync(Limit, TestContext.Current.CancellationToken);
        ((FaultyLibrary)library).Throws = false;
        player.End();
        await nowPlaying.QueueLastAsync([]).WaitAsync(Limit, TestContext.Current.CancellationToken);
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
        using var player = new Player(engine, log);
        using var nowPlaying = new NowPlaying(player, _library, _log, new Random(1));
        using var recorder = new NowPlayingRecorder(nowPlaying);
        await nowPlaying.PlayNowAsync(tracks, 0);

        _capture.PlayOut(() => nowPlaying.Current is { State: PlayerState.Stopped } now && NameOf(now) == "C", "the list has ended", () => $"{player.Current}; {nowPlaying.Current.State} {NameOf(nowPlaying.Current)}");

        Assert.Equal(["A", "B", "C"], recorder.Seen.Select(seen => NameOf(seen.Snapshot)).OfType<string>().Distinct());
        Assert.Contains(log.Entries, entry => entry.Level == LogLevel.Error);
        Assert.DoesNotContain(_log.Entries, entry => entry.Level == LogLevel.Error);
    }
}
