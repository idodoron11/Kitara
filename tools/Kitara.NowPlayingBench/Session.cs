using System.Diagnostics;
using Kitara.Audio;
using Kitara.Library;
using Kitara.Playback;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.NowPlayingBench;

/// <summary>Now Playing over an open <b>Library</b>, with the real player and Audio engine and an output that only this takes sound from.</summary>
internal sealed class Session : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    private readonly CaptureAudioOutput _output = new();
    private readonly AudioEngine _engine;
    private readonly Player _player;
    private readonly ILibrary _library;

    public Session(ILibrary library)
    {
        _library = library;
        _engine = new AudioEngine(_output, NullLogger<AudioEngine>.Instance);
        _player = new Player(_engine, NullLogger<Player>.Instance);
        NowPlaying = new NowPlaying(_player, library, NullLogger<NowPlaying>.Instance, new Random(1), StartUpMode.ResumePosition);
    }

    public INowPlaying NowPlaying { get; }

    /// <summary>
    /// The time from <paramref name="command"/>, which starts an <b>Entry</b>, to the first sound of its
    /// file. Returns once the command has finished and the list it made is saved.
    /// </summary>
    public async Task<TimeSpan> PlayAsync(Func<INowPlaying, Task> command)
    {
        await SettleAsync();
        GC.Collect(); // each run pays for its own garbage only
        using var opened = new ManualResetEventSlim();
        var before = _player.Current.OpenId;
        void OnChanged(object? sender, PlayerSnapshot snapshot)
        {
            if (snapshot.OpenId != before && snapshot.State == PlayerState.Playing) opened.Set();
        }

        _player.Changed += OnChanged;
        var clock = Stopwatch.StartNew();
        var running = command(NowPlaying);
        if (!opened.Wait(Timeout)) throw new TimeoutException("No Entry started.");
        var frames = new float[256];
        while (_output.Drain(frames) == 0)
        {
            if (clock.Elapsed > Timeout) throw new TimeoutException("No sound came.");
            Thread.SpinWait(100);
        }

        var time = clock.Elapsed;
        _player.Changed -= OnChanged;
        await running;
        await SettleAsync();
        return time;
    }

    /// <summary>The time a new Now Playing takes to bring back the saved list of <paramref name="count"/> <b>Entries</b>, its playing one opened paused.</summary>
    public static async Task<TimeSpan> RestoreAsync(ILibrary library, int count)
    {
        await library.SavePlaybackAsync((await library.ReadNowPlayingAsync()).Playback with { Position = TimeSpan.FromMilliseconds(5), State = SavedPlaybackState.Paused });
        GC.Collect();
        var clock = Stopwatch.StartNew();
        using var session = new Session(library);
        await session.NowPlaying.QueueLastAsync([]); // runs once the list is back
        var time = clock.Elapsed;
        var current = session.NowPlaying.Current;
        if (current.Entries.Count != count || current.State != PlayerState.Paused)
            throw new InvalidOperationException($"{current.Entries.Count} Entries came back, {current.State}.");
        return time;
    }

    /// <summary>The time <paramref name="command"/> takes until its change is in the snapshot. Returns once that is saved.</summary>
    public async Task<TimeSpan> TimeAsync(Action<INowPlaying> command)
    {
        await SettleAsync();
        GC.Collect();
        var clock = Stopwatch.StartNew();
        command(NowPlaying);
        await NowPlaying.QueueLastAsync([]); // runs after it
        var time = clock.Elapsed;
        await SettleAsync();
        return time;
    }

    /// <summary>The time from Next, in the restored list, until what it changed is saved.</summary>
    public static Task<TimeSpan> NextUntilSavedAsync(ILibrary library, int keepPlayed) =>
        TimeUntilSavedAsync(library, keepPlayed, nowPlaying => nowPlaying.Next());

    /// <summary>The time from toggling skip for every second <b>Entry</b> of the restored list until that is saved.</summary>
    public static Task<TimeSpan> SkipUntilSavedAsync(ILibrary library) =>
        TimeUntilSavedAsync(library, keepPlayed: 0, nowPlaying => nowPlaying.ToggleSkip([.. nowPlaying.Current.Entries.Where((_, place) => place % 2 == 1).Select(entry => entry.Id)]));

    /// <summary>Restores the list, and times <paramref name="command"/> until what it changed is saved, which closing Now Playing waits for.</summary>
    private static async Task<TimeSpan> TimeUntilSavedAsync(ILibrary library, int keepPlayed, Action<INowPlaying> command)
    {
        using var session = new Session(library);
        session.NowPlaying.SetKeepPlayed(keepPlayed);
        await session.NowPlaying.QueueLastAsync([]);
        await Task.Delay(1000); // the start-up's own saves
        GC.Collect();
        var clock = Stopwatch.StartNew();
        command(session.NowPlaying);
        session.NowPlaying.Dispose();
        return clock.Elapsed;
    }

    public void Dispose()
    {
        NowPlaying.Dispose(); // saves the list first
        _player.Dispose();
        _engine.Dispose();
        _output.Dispose();
    }

    /// <summary>Waits until every command has run and what it changed is saved.</summary>
    private async Task SettleAsync()
    {
        await NowPlaying.QueueLastAsync([]);
        await Task.Delay(50); // the save reaches the Library's writer, which runs its work in order
        var current = NowPlaying.Current;
        await _library.SavePlaybackAsync(new SavedPlayback(null, current.Playing?.Entry.Path, current.Position, SavedPlaybackState.Playing));
    }
}
