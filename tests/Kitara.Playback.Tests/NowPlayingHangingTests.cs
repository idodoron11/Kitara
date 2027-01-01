using System.Collections.Concurrent;
using Kitara.Audio;
using Kitara.Audio.Tests;
using Kitara.Fields;
using Kitara.Library;
using Kitara.Tags.Tests;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Playback.Tests;

/// <summary>A drive that hangs, seen from Now Playing: nobody waits long to hear whether a file is there, and what is asked meanwhile is done.</summary>
public sealed class NowPlayingHangingTests : LibraryTestBase
{
    private static readonly TimeSpan Patience = TimeSpan.FromMilliseconds(100);

    /// <summary>Only so that a test fails, and doesn't hang, when something waits for the drive: that stays away longer.</summary>
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(20);

    private readonly CaptureAudioOutput _capture = new();
    private readonly AudioEngine _engine;
    private readonly Player _player;
    private readonly NowPlaying _nowPlaying;
    private readonly NowPlayingRecorder _recorder;
    private readonly ManualResetEventSlim _isBack = new();
    private readonly ConcurrentBag<Thread> _late = [];
    private string _hanging = "";
    private volatile bool _fails; // once it is back
    private volatile int _asked; // how often the disk was
    private volatile bool _hangsInPool; // where the Library misses it

    public NowPlayingHangingTests()
    {
        foreach (var title in "ABC") TaggedMedia.Mp3(_music, title + ".mp3", new TestTags(Title: title.ToString()));
        ScanAsync().GetAwaiter().GetResult();
        _engine = new AudioEngine(_capture, NullLogger<AudioEngine>.Instance, patience: Patience) { Reading = Wait, Opening = Wait };
        _player = new Player(_engine, NullLogger<Player>.Instance);
        _nowPlaying = new NowPlaying(_player, _library, NullLogger<NowPlaying>.Instance, new Random(1), patience: Patience) { AskingDisk = Ask };
        _recorder = new NowPlayingRecorder(_nowPlaying);

        void Ask(string path)
        {
            Interlocked.Increment(ref _asked);
            Wait(path);
        }

        void Wait(string path)
        {
            if (Path.GetFileNameWithoutExtension(path) is not { Length: 1 } title || !Volatile.Read(ref _hanging).Contains(title, StringComparison.Ordinal)) return;
            _hangsInPool |= Thread.CurrentThread.IsThreadPoolThread;
            _late.Add(Thread.CurrentThread);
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
        Assert.All(_late, thread => Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "timed out waiting for a late thread")); // it can open a file only now, and the folder is deleted next
        base.Dispose();
    }

    private NowPlayingSnapshot Now => _nowPlaying.Current;

    private string? Playing => Path.GetFileNameWithoutExtension(Now.Playing?.Entry.Path);

    private Task PlayAsync(string titles, int start = 0) =>
        _nowPlaying.PlayNowAsync([.. titles.Select(title => _tracks[title.ToString()])], start).WaitAsync(Guard, TestContext.Current.CancellationToken);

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
        await _nowPlaying.PlayFileAsync(path).WaitAsync(Guard, TestContext.Current.CancellationToken);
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

    public enum Drive
    {
        NeverAnswers,
        HangsOnlyInOpens,
        AnswersTooLate,
    }

    /// <summary>All that was asked before counts for what is saved, so the last start does.</summary>
    [Theory]
    [InlineData(Drive.NeverAnswers, 1)]
    [InlineData(Drive.NeverAnswers, 41)]
    [InlineData(Drive.HangsOnlyInOpens, 41)]
    [InlineData(Drive.AnswersTooLate, 41)]
    public async Task Closing_waits_as_long_however_much_was_asked_for_and_saves_where_it_was(Drive drive, int starts)
    {
        WaitsInVain ofNowPlaying = new(_nowPlaying.Patience), ofEngine = new(_engine.Patience);
        using var isTooLate = new SemaphoreSlim(0);
        if (drive == Drive.HangsOnlyInOpens) _nowPlaying.AskingDisk = null;
        if (drive == Drive.AnswersTooLate)
        {
            _nowPlaying.AskingDisk = _ => isTooLate.Wait(TimeSpan.FromSeconds(60));
            _nowPlaying.Patience.Waited += (_, answers) =>
            {
                if (!answers) isTooLate.Release();
            };
        }

        _hanging = "ABC";
        await PlayAsync("ABC");
        using var closes = HoldNowPlaying();
        for (var i = 0; i < starts; i++) _ = PlayAsync("ABC", i % 3);
        _nowPlaying.PlayEntry(Now.Entries[1].Id); // of a list that is gone by then

        var (asked, opens) = (_asked, 0);
        if (drive == Drive.NeverAnswers) _engine.Opening = _ => Interlocked.Increment(ref opens);
        var before = (NowPlaying: ofNowPlaying.Total, Engine: ofEngine.Total);

        await CloseAsync(closes);

        Assert.InRange(ofNowPlaying.Total - before.NowPlaying, 0, Patience.TotalMilliseconds);
        Assert.InRange(ofEngine.Total - before.Engine, 0, 2 * Patience.TotalMilliseconds); // for all that was asked, and for the threads to end
        Assert.Equal(0, opens); // what could hold it up is not even asked
        Assert.Equal(asked, _asked);
        Assert.False(_hangsInPool);
        var saved = await _library.ReadNowPlayingAsync(TestContext.Current.CancellationToken);
        Assert.Equal(3, saved.Entries.Count);
        Assert.Equal(PlaysFromItsStart((starts - 1) % 3, "ABC"[(starts - 1) % 3]), saved.Playback);
    }

    private SavedPlayback PlaysFromItsStart(int place, char title) => new(place, Mp3(title.ToString()), TimeSpan.Zero, SavedPlaybackState.Playing);

    /// <summary>Has its thread stand still, so that all that is asked from here on still waits for its turn when closing begins.</summary>
    /// <returns>What lets it go on.</returns>
    private ManualResetEventSlim HoldNowPlaying()
    {
        ManualResetEventSlim isHeld = new(), goesOn = new();
        _nowPlaying.Changed += (_, _) =>
        {
            isHeld.Set();
            goesOn.Wait(TimeSpan.FromSeconds(60));
        };
        _nowPlaying.FollowCursor(null); // which raises it
        Assert.True(isHeld.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken), "timed out waiting until it is held");
        return goesOn;
    }

    /// <summary>Closes all, and lets Now Playing go on once that has begun.</summary>
    private async Task CloseAsync(ManualResetEventSlim goesOn)
    {
        // On a thread of its own, as in Kitara: this one is of the pool, which the Library needs meanwhile.
        var closing = Task.Factory.StartNew(
            () =>
            {
                _nowPlaying.Dispose();
                _player.Dispose();
                _engine.Dispose();
            },
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        while (!_nowPlaying.QueueNextAsync([]).IsCompleted) await Task.Delay(1, TestContext.Current.CancellationToken); // it takes commands until it closes
        goesOn.Set();
        await closing.WaitAsync(Guard, TestContext.Current.CancellationToken);
    }

    /// <summary>What is asked for last, with a file whose drive hangs, while another plays.</summary>
    public enum Last
    {
        Entry,
        Tracks,
        Skip,
        SkipPastMissing,
    }

    public static TheoryData<Last, bool> LastOfAll => new MatrixTheoryData<Last, bool>(Enum.GetValues<Last>(), [false, true]);

    /// <summary>The Entry before plays on until the closing: where that is, that it ends or that another follows it is not about the one asked for.</summary>
    [Theory]
    [MemberData(nameof(LastOfAll))]
    public async Task What_was_asked_for_last_is_saved_at_its_start_whatever_the_one_before_still_did(Last last, bool isBeforeOver)
    {
        if (last == Last.SkipPastMissing)
        {
            File.Delete(Mp3("C"));
            _nowPlaying.Patience.Each = Guard / 10; // or a slow computer doesn't say in time that it is missing
        }

        await PlayAsync("ACB");
        Take(4800, "the one before plays");
        _recorder.WaitFor(s => s.Position > TimeSpan.Zero);
        using var closes = HoldNowPlaying();
        _hanging = "B";
        switch (last)
        {
            case Last.Entry:
                _nowPlaying.PlayEntry(Now.Entries[2].Id);
                break;
            case Last.Tracks:
                _ = PlayAsync("ACB", start: 2);
                break;
            case Last.Skip:
                _nowPlaying.Next();
                _nowPlaying.Next();
                break;
            case Last.SkipPastMissing:
                _nowPlaying.Next();
                break;
        }

        var (place, joins) = (_player.Current.Position, _player.Current.JoinCount);
        _capture.PlayOut(
            () => _player.Current is var now && (now.State == PlayerState.Stopped || now.JoinCount > joins || _engine.HasEnded || (!isBeforeOver && now.Position > place)),
            "the one before has played on",
            take: () =>
            {
                if (!isBeforeOver) Thread.Sleep(1); // else it is over before the player looks where it is
                return _capture.Drain(new float[48 * 2]);
            });

        await CloseAsync(closes);

        var saved = await _library.ReadNowPlayingAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["A", "C", "B"], saved.Entries.Select(entry => Path.GetFileNameWithoutExtension(entry.Path)));
        Assert.Equal(PlaysFromItsStart(2, 'B'), saved.Playback);
    }
}

/// <summary>What is asked of disks, of which one doesn't answer.</summary>
public sealed class DiskQuestionsTests
{
    private readonly DiskQuestions _disks = new(TimeSpan.FromSeconds(20)); // what a disk that works needs on a slow computer
    private readonly string _path = Path.GetFullPath("song.mp3");

    [Fact]
    public void A_disk_that_owes_an_answer_is_asked_nothing_else_and_its_late_answer_counts_for_the_next_who_asks_the_same()
    {
        using var isBack = new ManualResetEventSlim();
        var ofOneThatWorks = _disks.Patience.Each;
        _disks.Patience.Each = TimeSpan.FromMilliseconds(50);
        Assert.Equal("?", Ask("there", () =>
        {
            isBack.Wait(TimeSpan.FromSeconds(20));
            return "no";
        }));
        Assert.Equal("?", Ask("other", () => throw new InvalidOperationException("It was asked.")));

        isBack.Set();
        _disks.Patience.Each = ofOneThatWorks;

        var late = "?";
        Assert.True(SpinWait.SpinUntil(() => (late = Ask("there", () => "asked again")) != "?", TimeSpan.FromSeconds(20)));
        Assert.Equal("no", late);
        Assert.Equal("yes", Ask("there", () => "yes")); // once: it may be another by now
    }

    [Fact]
    public void A_question_that_fails_fails_for_who_asks() => Assert.Throws<IOException>(() => Ask("there", () => throw new IOException()));

    private string Ask(string question, Func<string> ask) => _disks.Ask(_path, question, ask, "?");
}
