using System.Diagnostics;
using Kitara.RandomPlayback;

namespace Kitara.Playback.Tests;

/// <summary>
/// Long, messy use of all that plays: random commands to the transport, the list, the sound and the devices, over the real <b>Library</b>, player and Audio engine. After
/// each, what Now Playing says and what is heard are compared with what a user expects. The same commands run in real time with tools/Kitara.RandomPlayback.
/// </summary>
public sealed class RandomPlaybackTests : LibraryTestBase
{
    /// <summary>KITARA_RANDOM_PLAYBACK_SEEDS runs others, such as "17" or "100-120".</summary>
    private static readonly string? OtherSeeds = Environment.GetEnvironmentVariable("KITARA_RANDOM_PLAYBACK_SEEDS");

    private static readonly int Commands = int.TryParse(Environment.GetEnvironmentVariable("KITARA_RANDOM_PLAYBACK_COMMANDS"), out var count) ? count : 300;

    /// <summary>Fixed ones: a change of Kitara that fails is told from bad luck, and the same everywhere. The run in real time takes others.</summary>
    public static TheoryData<int> Seeds
    {
        get
        {
            if (OtherSeeds is not { Length: > 0 } others) return [.. Enumerable.Range(1, 4)];
            int[] ends = [.. others.Split('-').Select(int.Parse)];
            return [.. Enumerable.Range(ends[0], ends[^1] - ends[0] + 1)];
        }
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public async Task Whatever_is_asked_in_whatever_order_plays_the_right_entry_at_the_right_place(int seed)
    {
        var tracks = await TestTrack.MakeAsync(_music, _library, TestContext.Current.CancellationToken);
        var session = new CapturedSession(seed, tracks, _library);
        var clock = Stopwatch.StartNew();
        try
        {
            session.Run(Command.From(seed).Take(Commands));
            TestContext.Current.TestOutputHelper?.WriteLine($"Seed {seed}: {session.Step} commands, {session.Joins} Entries started by themselves, the disks hung {session.Hangs} times, listened {session.Listened} times, {session.LevelsHeard} of them also to how loud it is, {clock.Elapsed.TotalSeconds:0} s");
        }
        catch (PlaybackFault fault)
        {
            if (fault.IsHang) session = null; // closing it would hang too
            Assert.Fail(fault.Message);
        }
        finally
        {
            session?.Dispose();
        }
    }

    [Fact]
    public void The_same_seed_gives_the_same_commands()
    {
        Assert.Equal(Command.From(5).Take(500), Command.From(5).Take(500));
        Assert.NotEqual(Command.From(5).Take(5), Command.From(6).Take(5));
    }
}
