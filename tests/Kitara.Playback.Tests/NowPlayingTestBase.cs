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
    /// the next Entry could else start before a command given two seconds of music earlier.
    /// </summary>
    protected void PlayOut(NowPlaying nowPlaying, Func<bool> until, string what)
    {
        nowPlaying.Settle(_player);
        _capture.PlayOut(until, what);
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
    public static void PlayOut(this CaptureAudioOutput output, Func<bool> until, string what)
    {
        var buffer = new float[4800 * 2];
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!until())
        {
            Assert.True(DateTime.UtcNow < deadline, $"timed out waiting until {what}");
            if (output.Drain(buffer) == 0) Thread.Sleep(1);
        }
    }
}
