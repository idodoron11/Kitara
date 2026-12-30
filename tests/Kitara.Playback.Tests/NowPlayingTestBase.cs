using Kitara.Audio;
using Kitara.Audio.Tests;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Playback.Tests;

/// <summary>The real player and Audio engine over capture output, with a real <b>Library</b>. A test class starts its own Now Playing over them, and disposes it first.</summary>
public abstract class NowPlayingTestBase : LibraryTestBase
{
    protected readonly CaptureAudioOutput _capture = new();
    protected readonly AudioEngine _engine;
    protected readonly Player _player;

    protected NowPlayingTestBase()
    {
        _engine = new AudioEngine(_capture, NullLogger<AudioEngine>.Instance);
        _player = new Player(_engine, NullLogger<Player>.Instance);
    }

    public override void Dispose()
    {
        _player.Dispose();
        _engine.Dispose();
        _capture.Dispose();
        base.Dispose();
    }

    /// <summary>A Now Playing over the player and the Library, whose random numbers start from <paramref name="seed"/>.</summary>
    protected NowPlaying Start(int seed) => new(_player, _library, NullLogger<NowPlaying>.Instance, new Random(seed));

    /// <summary>
    /// Takes what plays from the output until <paramref name="until"/> holds, once everything asked of
    /// <paramref name="nowPlaying"/> so far has reached the player. This is so much faster than a device that
    /// the next Entry could else start before a command given two seconds of music earlier. For what stays so
    /// once it holds, such as the end of the list: for a Track that starts there is <see cref="PlayTracks"/>.
    /// </summary>
    protected void PlayOut(NowPlaying nowPlaying, Func<bool> until, string what)
    {
        nowPlaying.Settle(_player);
        _capture.PlayOut(until, what, () => Describe(nowPlaying));
    }

    /// <summary>
    /// Takes the playing Track, whose first sample is still to come, to its end, and those that follow it by themselves: <paramref name="count"/> in all,
    /// each as long as the first. Then it takes a second more (less if a fade out came first), so the one that plays now cannot end before the test goes on.
    /// Waiting for that one to be announced instead could take it to its end as well, and another could play by the time the test looks.
    /// </summary>
    protected void PlayTracks(NowPlaying nowPlaying, int count)
    {
        nowPlaying.Settle(_player); // so its length is known
        var length = nowPlaying.Current.Duration;
        Assert.InRange(length, TimeSpan.FromSeconds(2.5), TimeSpan.MaxValue);
        PlayFor(nowPlaying, (count * length.TotalSeconds) + 1, $"{count} Tracks have played");
    }

    /// <summary>Takes just as much as is heard in <paramref name="seconds"/>, however far the player and Now Playing have come, and then waits until they have announced all of it.</summary>
    protected void PlayFor(NowPlaying nowPlaying, double seconds, string what)
    {
        nowPlaying.Settle(_player);
        var left = (int)(seconds * _capture.Format.SampleRate);
        var buffer = new float[4800 * 2];
        _capture.PlayOut(
            () => left == 0, what, () => $"{left} frames are left; {Describe(nowPlaying)}",
            () =>
            {
                var got = _capture.Drain(buffer.AsSpan(0, Math.Min(left, 4800) * 2));
                left -= got;
                return got;
            });
        nowPlaying.Settle(_player); // all of it is announced
    }

    /// <summary>Where playback is, for a test that waited too long.</summary>
    protected string Describe(NowPlaying nowPlaying)
    {
        var (player, now) = (_player.Current, nowPlaying.Current);
        return $"{player.OpenId} Tracks had started, {player.JoinCount} of them by joining the one before; the player: {player}, all of its file taken: {_engine.HasEnded}; "
            + $"Now Playing: {now.State} {Path.GetFileName(now.Playing?.Entry.Path)} at {now.Position}, next {Path.GetFileName(now.Next?.Path)}, repeat {now.Repeat}";
    }
}

internal static class NowPlayingExtensions
{
    /// <summary>Waits until all that was asked so far has been done, by Now Playing and then by the player.</summary>
    public static void Settle(this NowPlaying nowPlaying, IPlayer player)
    {
        nowPlaying.QueueLastAsync([]).GetAwaiter().GetResult();
        player.HoldNextAsync().GetAwaiter().GetResult(); // the only way to hear that the player has come so far
        nowPlaying.QueueLastAsync([]).GetAwaiter().GetResult(); // after which Now Playing itself has to let the next start
    }
}

internal static class CaptureAudioOutputExtensions
{
    /// <summary>Takes what plays until the fade out of a pause or a stop is over.</summary>
    public static void PlayFadeOut(this CaptureAudioOutput output) => output.PlayOut(() => output.IsFadedOut, "it is silent");

    /// <summary>Takes what plays from the output, as a device would but faster, until <paramref name="until"/> holds.</summary>
    /// <param name="state">What to say of the state when that takes too long.</param>
    /// <param name="take">Takes some and gives how many frames; null for as many as are there, up to 100 ms.</param>
    public static void PlayOut(this CaptureAudioOutput output, Func<bool> until, string what, Func<string>? state = null, Func<int>? take = null)
    {
        var buffer = new float[4800 * 2];
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!until())
        {
            if (DateTime.UtcNow >= deadline) Assert.Fail($"timed out waiting until {what}; {state?.Invoke()}");
            if ((take?.Invoke() ?? output.Drain(buffer)) == 0) Thread.Sleep(1);
        }
    }
}
