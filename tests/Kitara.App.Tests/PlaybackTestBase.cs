using Avalonia.Threading;
using Kitara.Audio;
using Kitara.Audio.Tests;
using Kitara.Playback;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests;

/// <summary>
/// What most App tests stand on: real Playback and Audio over capture output, and a temporary
/// folder for the media they write. Disposed in reverse order of creation.
/// </summary>
public abstract class PlaybackTestBase : IDisposable
{
    protected readonly string _folder = TestMedia.TempFolder();
    protected readonly CaptureAudioOutput _capture = new();
    protected readonly AudioEngine _engine;
    protected readonly Player _player;

    protected PlaybackTestBase()
    {
        _engine = new AudioEngine(_capture, NullLogger<AudioEngine>.Instance);
        _player = new Player(_engine, NullLogger<Player>.Instance);
    }

    public virtual void Dispose()
    {
        _player.Dispose();
        _engine.Dispose();
        _capture.Dispose();
        Directory.Delete(_folder, recursive: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Runs the UI thread's queued work until <paramref name="condition"/> holds (10 s at most).</summary>
    protected static void UiWaitUntil(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"timed out waiting until {what}");
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
    }
}
