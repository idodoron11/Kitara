using System.Diagnostics;
using Kitara.Audio;
using Kitara.Audio.Tests;
using Kitara.Fields;
using Kitara.Tags.Tests;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Playback.Tests;

/// <summary>A drive that hangs, seen from Now Playing: nobody waits long to hear whether a file is there, and what is asked meanwhile is done.</summary>
public sealed class NowPlayingHangingTests : LibraryTestBase
{
    private static readonly TimeSpan Patience = TimeSpan.FromMilliseconds(100);

    private readonly CaptureAudioOutput _capture = new();
    private readonly AudioEngine _engine;
    private readonly Player _player;
    private readonly NowPlaying _nowPlaying;
    private readonly NowPlayingRecorder _recorder;
    private readonly ManualResetEventSlim _isBack = new();
    private string _hanging = "";
    private volatile bool _fails; // once it is back
    private volatile bool _hangsInPool; // where the Library misses it

    public NowPlayingHangingTests()
    {
        foreach (var title in "ABC") TaggedMedia.Mp3(_music, title + ".mp3", new TestTags(Title: title.ToString()));
        ScanAsync().GetAwaiter().GetResult();
        _engine = new AudioEngine(_capture, NullLogger<AudioEngine>.Instance, patience: Patience) { Reading = Wait, Opening = Wait };
        _player = new Player(_engine, NullLogger<Player>.Instance);
        _nowPlaying = new NowPlaying(_player, _library, NullLogger<NowPlaying>.Instance, new Random(1), patience: Patience) { AskingDisk = Wait };
        _recorder = new NowPlayingRecorder(_nowPlaying);

        void Wait(string path)
        {
            if (Path.GetFileNameWithoutExtension(path) is not { Length: 1 } title || !Volatile.Read(ref _hanging).Contains(title, StringComparison.Ordinal)) return;
            _hangsInPool |= Thread.CurrentThread.IsThreadPoolThread;
            _isBack.Wait(TimeSpan.FromSeconds(60));
            if (_fails) throw new IOException("It went away.");
        }
    }

    public override void Dispose()
    {
        _isBack.Set();
        _recorder.Dispose();
        _nowPlaying.Dispose();
        _player.Dispose();
        _engine.Dispose();
        _capture.Dispose();
        base.Dispose();
    }

    private NowPlayingSnapshot Now => _nowPlaying.Current;

    private string? Playing => Path.GetFileNameWithoutExtension(Now.Playing?.Entry.Path);

    private Task PlayAsync(string titles, int start = 0) =>
        _nowPlaying.PlayNowAsync([.. titles.Select(title => _tracks[title.ToString()])], start).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

    [Fact]
    public async Task An_entry_whose_drive_hangs_is_the_playing_one_with_its_length_and_any_other_starts_meanwhile()
    {
        _hanging = "A";

        await PlayAsync("ABC");
        Assert.Equal((PlayerState.Playing, "A", TimeSpan.Zero, null), (Now.State, Playing, Now.Position, Now.LastError));
        Assert.Equal(Now.Playing!.Fields[FieldCode.FileDuration].Time, Now.Duration);
        Assert.Equal(0, _capture.Drain(new float[960]));

        _nowPlaying.Next();
        _recorder.WaitFor(s => s.State == PlayerState.Playing && Path.GetFileNameWithoutExtension(s.Playing!.Entry.Path) == "B");
        Take(4800, "the other plays");
        _isBack.Set();

        Take(4800, "it goes on");
        Assert.Equal(("B", null), (Playing, Now.PassedOver));
    }

    /// <summary>So many frames, and no more: the Entries are short.</summary>
    private void Take(int frames, string what) => _capture.PlayOut(() => frames == 0, what, take: () =>
    {
        var got = _capture.Drain(new float[Math.Min(frames, 480) * 2]);
        frames -= got;
        return got;
    });

    [Fact]
    public async Task One_that_can_not_be_opened_in_the_end_is_passed_over()
    {
        _hanging = "A";
        await PlayAsync("ABC");

        _fails = true;
        _isBack.Set();

        var next = _recorder.WaitFor(s => s.State == PlayerState.Playing && Path.GetFileNameWithoutExtension(s.Playing!.Entry.Path) == "B");
        Assert.Equal(Mp3("A"), next.PassedOver!.Path);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_file_outside_the_Library_has_its_title_once_its_drive_gives_it(bool isLeftBefore)
    {
        var path = TaggedMedia.Mp3(Directory.CreateDirectory(Path.Combine(_folder, "other")).FullName, "D.mp3", new TestTags(Title: "The title"));
        _hanging = "D";
        await _nowPlaying.PlayFileAsync(path).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(("D", 0), (Playing, Now.Playing!.Fields.Count));
        if (isLeftBefore) await PlayAsync("A");

        _isBack.Set();

        if (!isLeftBefore)
        {
            _recorder.WaitFor(s => s.Playing?.Fields[FieldCode.Title].Text == "The title");
            return;
        }

        Take(4800, "the other plays");
        Assert.Equal("A", Now.Playing!.Fields[FieldCode.Title].Text);
    }

    /// <summary>All that was asked before counts for what is saved, so the last start does.</summary>
    [Theory]
    [InlineData(11)]
    [InlineData(40)]
    public async Task Closing_waits_for_none_of_it_and_saves_where_it_was(int starts)
    {
        _hanging = "ABC";
        await PlayAsync("ABC");
        using ManualResetEventSlim isHeld = new(), closes = new();
        _nowPlaying.Changed += (_, _) => // on Now Playing's thread: all but the first still wait for their turn as closing begins
        {
            isHeld.Set();
            closes.Wait(TimeSpan.FromSeconds(60));
        };
        for (var i = 0; i < starts; i++) _ = PlayAsync("ABC", i % 3);
        _nowPlaying.PlayEntry(Now.Entries[1].Id); // of a list that is gone by then

        Assert.True(isHeld.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken));
        var opens = 0;
        _engine.Opening = _ => Interlocked.Increment(ref opens);

        // On a thread of its own, as in Kitara: this one is of the pool, which the Library needs meanwhile.
        var closing = Task.Factory.StartNew(
            () =>
            {
                var since = Stopwatch.GetTimestamp();
                _nowPlaying.Dispose();
                _player.Dispose();
                _engine.Dispose();
                return Stopwatch.GetElapsedTime(since);
            },
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        while (!_nowPlaying.QueueNextAsync([]).IsCompleted) await Task.Delay(1, TestContext.Current.CancellationToken); // it takes commands until it closes
        closes.Set();
        var took = await closing;

        Assert.InRange(took, TimeSpan.Zero, TimeSpan.FromSeconds(2));
        Assert.Equal(0, opens); // so how long it takes hardly depends on how many were asked for
        Assert.False(_hangsInPool);
        var saved = await _library.ReadNowPlayingAsync(TestContext.Current.CancellationToken);
        Assert.Equal(3, saved.Entries.Count);
        Assert.Equal(new Kitara.Library.SavedPlayback((starts - 1) % 3, Mp3("ABC"[(starts - 1) % 3].ToString()), TimeSpan.Zero, Kitara.Library.SavedPlaybackState.Playing), saved.Playback);
    }
}

/// <summary>What is asked of disks, of which one doesn't answer.</summary>
public sealed class DiskQuestionsTests
{
    private readonly DiskQuestions _disks = new(TimeSpan.FromMilliseconds(50));
    private readonly string _path = Path.GetFullPath("song.mp3");

    [Fact]
    public void A_disk_that_owes_an_answer_is_asked_nothing_else_and_its_late_answer_counts_for_the_next_who_asks_the_same()
    {
        using var isBack = new ManualResetEventSlim();
        Assert.Equal("?", Ask("there", () =>
        {
            isBack.Wait(TimeSpan.FromSeconds(20));
            return "no";
        }));
        Assert.Equal("?", Ask("other", () => throw new InvalidOperationException("It was asked.")));

        isBack.Set();

        var late = "?";
        Assert.True(SpinWait.SpinUntil(() => (late = Ask("there", () => "asked again")) != "?", TimeSpan.FromSeconds(20)));
        Assert.Equal("no", late);
        Assert.Equal("yes", Ask("there", () => "yes")); // once: it may be another by now
    }

    [Fact]
    public void A_question_that_fails_fails_for_who_asks() => Assert.Throws<IOException>(() => Ask("there", () => throw new IOException()));

    private string Ask(string question, Func<string> ask) => _disks.Ask(_path, question, ask, "?");
}
