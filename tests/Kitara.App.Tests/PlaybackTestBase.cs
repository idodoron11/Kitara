using Avalonia.Threading;
using Kitara.Audio;
using Kitara.Audio.Tests;
using Kitara.Library;
using Kitara.Playback;
using Kitara.Tags;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests;

/// <summary>
/// What most App tests stand on: real Playback and Audio over capture output, a real
/// <b>Library</b> (SQLite and the Tags module) in a temporary folder, and that folder for the media
/// they write. Disposed in reverse order of creation.
/// </summary>
public abstract class PlaybackTestBase : IDisposable
{
    protected readonly string _folder = TestMedia.TempFolder();
    protected readonly CaptureAudioOutput _capture = new();
    protected readonly AudioEngine _engine;
    protected readonly Player _player;
    protected readonly SqliteLibrary _library;
    protected readonly NowPlaying _nowPlaying;

    /// <param name="tagReader">What the <b>Library</b> reads tags with; the real one by default.</param>
    protected PlaybackTestBase(ITagReader? tagReader = null)
    {
        _engine = new AudioEngine(_capture, NullLogger<AudioEngine>.Instance);
        _player = new Player(_engine, NullLogger<Player>.Instance);
        _library = SqliteLibrary.Open(Path.Combine(_folder, "library"), tagReader ?? new TagReader(), NullLogger<SqliteLibrary>.Instance, probe: new FFmpegAudioProbe());
        _nowPlaying = new NowPlaying(_player, _library, NullLogger<NowPlaying>.Instance);
    }

    public virtual void Dispose()
    {
        _nowPlaying.Dispose();
        _library.Dispose();
        _player.Dispose();
        _engine.Dispose();
        _capture.Dispose();
        SqliteConnection.ClearAllPools();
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
