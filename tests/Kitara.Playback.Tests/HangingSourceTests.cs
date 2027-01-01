using System.Collections.Concurrent;
using Kitara.Audio;
using Kitara.Audio.Tests;

namespace Kitara.Playback.Tests;

/// <summary>A source that hangs, as a share that is away: what was read ahead plays on, and what the user asks for is done meanwhile.</summary>
public sealed class HangingSourceTests : FadeTestBase
{
    private const int ReadSeconds = 20;

    /// <summary>Only so that a test fails, and doesn't hang, when something waits for the source: that stays away longer.</summary>
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(20);

    private static readonly TimeSpan Patience = TimeSpan.FromMilliseconds(100);

    private readonly ManualResetEventSlim _isBack = new();
    private readonly ManualResetEventSlim _hangs = new();
    private readonly Lock _lock = new();
    private string? _hanging;
    private int _readsLeft;
    private volatile bool _fails; // once it is back
    private volatile Thread? _late; // the first that hung

    public HangingSourceTests(Files files) : base(files, patience: Patience)
    {
        _player.SetBufferLength(TimeSpan.FromSeconds(30));
        _engine.Reading = _engine.Opening = path =>
        {
            lock (_lock)
            {
                if (path != _hanging || _readsLeft-- > 0) return;
            }

            Interlocked.CompareExchange(ref _late, Thread.CurrentThread, null);
            _hangs.Set();
            _isBack.Wait(TimeSpan.FromSeconds(60));
            if (_fails) throw new IOException("It went away.");
        };
    }

    public override void Dispose()
    {
        _isBack.Set();
        base.Dispose();
    }

    private protected override async Task OpenAsync(string path)
    {
        await base.OpenAsync(path);
        WaitUntilRead(path == _files.Brief ? Files.BriefFrames : Enough);
    }

    private const int Enough = Rate * 3 / 2; // more than an open waits for

    /// <summary>
    /// So much of what plays is in its deck. A device takes its time for that, and a slow disk gives it sooner; but here it is listened to at once. As a source that is late
    /// isn't waited for then, it would be over too early.
    /// </summary>
    private void WaitUntilRead(int frames) => WaitUntil(() => _output.LeftIn(_output.PlayingDeck) >= frames, "enough of it is read");

    /// <summary>From here on the source of the file hangs once so much of it has been read.</summary>
    private void LetHang(string path, double seconds)
    {
        lock (_lock) (_hanging, _readsLeft) = (path, (int)(seconds * 10) + 1); // 100 ms at a time, after the open
    }

    private void WaitUntilItHangs() => Assert.True(_hangs.Wait(TimeSpan.FromSeconds(20)), "timed out waiting until it hangs");

    /// <summary>Has played 100 ms of the first file, of which 20 s were read.</summary>
    private async Task PlayWhatHangsAsync()
    {
        LetHang(_files.Paths[0], ReadSeconds);
        await PlayFileAsync(0);
        WaitUntilItHangs();
        Assert.Equal(4800, Listen(4800).Length);
        Assert.Equal((ReadSeconds * Rate) - 4800, _output.LeftIn(0));
    }

    /// <summary>The source is back: whoever was left behind lets go of the file, and none of it gets to what plays now.</summary>
    private void ComeBack(int heard = -1)
    {
        _isBack.Set();
        if (heard >= 0)
        {
            ListenUntil(() => _heard.Count(frame => frame.File == heard) >= Rate, "a second of it was heard");
            Assert.Equal(heard, _last.File);
        }
    }

    /// <summary>All commands given before have run, though the source hangs.</summary>
    private async Task SettleAsync()
    {
        await _player.HoldNextAsync().WaitAsync(Guard, TestContext.Current.CancellationToken);
        Assert.False(_isBack.IsSet);
    }

    /// <summary>What the user asks for while it is waited for the source.</summary>
    public enum Then
    {
        Nothing,
        Pause,
        PauseAndPlay,
        Stop,
        Seek,
        AnotherFile,
        AnotherDevice,
    }

    private static TheoryData<Then, bool> AllThen(params bool[] also)
    {
        var all = new TheoryData<Then, bool>();
        foreach (var then in Enum.GetValues<Then>())
        {
            foreach (var value in also) all.Add(then, value);
        }

        return all;
    }

    public static TheoryData<Then, bool> AfterSeek => AllThen(true, false);

    public static TheoryData<Then, bool> AfterOpen => AllThen(true, false);

    /// <summary>Asks for it, lets the source come back, and checks that it is the same as with a source that had never hung.</summary>
    /// <param name="file">What is waited for.</param>
    /// <param name="place">And where in it.</param>
    private async Task AskAndComeBackAsync(Then then, int file, TimeSpan place)
    {
        var (device, state) = (_speakers, PlayerState.Playing);
        switch (then)
        {
            case Then.Pause:
                Do(player => player.Pause(), PlayerState.Paused);
                state = PlayerState.Paused;
                break;
            case Then.PauseAndPlay:
                Do(player => player.Pause(), PlayerState.Paused);
                Do(player => player.Play(), PlayerState.Playing);
                break;
            case Then.Stop:
                Do(player => player.Stop(), PlayerState.Stopped);
                (state, place) = (PlayerState.Stopped, TimeSpan.Zero);
                break;
            case Then.Seek:
                place = TimeSpan.FromSeconds(12);
                _player.Seek(place);
                break;
            case Then.AnotherFile:
                await _player.OpenAsync(_files.Paths[2]).WaitAsync(Guard, TestContext.Current.CancellationToken);
                ListenUntil(() => _last.File == 2, "the other plays, though the first still hangs", step: 1);
                Assert.Equal(0, _last.Frame);
                WaitUntilRead(Enough);
                break;
            case Then.AnotherDevice:
                if (_capture.Format != default) MoveTo(_headphones);
                else _player.SetOutputDevice(_headphones.Device);
                device = _headphones;
                break;
        }

        await SettleAsync();
        if (then != Then.AnotherFile)
        {
            ListenToWhatIsLeft();
            Assert.Equal((state, place, _files.Paths[file]), (_player.Current.State, _player.Current.Position, _player.Current.Path));
        }

        var silentFrom = _heard.Count;
        ComeBack();
        if (then == Then.AnotherFile)
        {
            Listen(Rate);
            Assert.Equal(2, _last.File);
            if (OperatingSystem.IsWindows()) WaitUntil(() => IsClosed(_files.Paths[file]), "the first is closed");
            return;
        }

        if (state != PlayerState.Playing)
        {
            if (OperatingSystem.IsWindows() && state == PlayerState.Stopped) WaitUntil(() => IsClosed(_files.Paths[file]), "it is closed");
            WaitUntil(() => !_late!.IsAlive, "the late thread has done all that it does");
            await _player.HoldNextAsync(); // and the player what it makes of that,
            await _player.HoldNextAsync(); // which comes after a command
            Listen(Rate / 10);
            Assert.DoesNotContain(_heard.Skip(silentFrom), heard => heard.Gain > 0);
            Assert.Equal((state, place), (_player.Current.State, _player.Current.Position));
            if (state == PlayerState.Stopped) return;
            Do(player => player.Play(), PlayerState.Playing);
        }

        ListenUntil(() => _last.Gain == 1, "it plays");
        var first = _heard.Skip(silentFrom).First(heard => heard.Gain > 0);
        Assert.Equal(file, first.File);
        Assert.InRange(first.Frame, FrameAt(place), FrameAt(place) + 1); // the first of a ramp is silent
        WaitUntil(() => _player.Current is { State: PlayerState.Playing, Duration.TotalSeconds: 30 } now && now.Position > place, "the player is there");
        Assert.Equal(device, _capture.OpenDevice);
    }

    /// <summary>What sounds while it is waited for is over: the cut of a seek, or the fade of the file before. After that the device goes on for a second and gets nothing.</summary>
    private void ListenToWhatIsLeft()
    {
        for (var silence = 0; silence < 100; silence++)
        {
            if (Listen(480).Length > 0) silence = 0;
            else if (silence % 10 == 0) Thread.Sleep(1); // for the player to follow
        }

        Assert.Equal(0, _last.Gain);
    }

    [Theory]
    [MemberData(nameof(AfterSeek))]
    public async Task A_seek_holds_at_once_and_it_plays_there_when_the_source_is_back(Then then, bool isFadedOut)
    {
        await PlayWhatHangsAsync();
        var place = TimeSpan.FromSeconds(25);

        _player.Seek(place);
        WaitUntil(() => _player.Current.Position == place, "the position is there");
        if (isFadedOut)
        {
            ListenToWhatIsLeft();
            await SettleAsync();
        }

        await AskAndComeBackAsync(then, file: 0, place);
    }

    [Theory]
    [MemberData(nameof(AfterOpen))]
    public async Task A_file_starts_when_its_source_is_back(Then then, bool anotherPlays)
    {
        if (anotherPlays) await PlayAsync(0.1);
        LetHang(_files.Paths[1], -0.1); // in the open

        var opened = await _player.OpenAsync(_files.Paths[1]).WaitAsync(Guard, TestContext.Current.CancellationToken);
        Assert.Equal((PlayerState.Playing, _files.Paths[1], null), (opened.State, opened.Path, opened.LastError));

        await AskAndComeBackAsync(then, file: 1, TimeSpan.Zero);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_read_that_fails_in_the_end_is_an_error_unless_the_user_has_moved_on(bool hasMovedOn)
    {
        await PlayWhatHangsAsync();
        _player.Seek(TimeSpan.FromSeconds(25));
        await SettleAsync();
        ListenToWhatIsLeft();
        if (hasMovedOn) await _player.OpenAsync(_files.Paths[2]);

        _fails = true;
        ComeBack();

        if (hasMovedOn)
        {
            ListenUntil(() => _heard.Count(heard => heard.File == 2) >= Rate, "the other plays");
            Assert.Null(_player.Current.LastError);
            return;
        }

        ListenUntil(() => _player.Current is { State: PlayerState.Stopped, LastError.Path: { } path } && path == _files.Paths[0], "it has failed");
    }

    /// <summary>The disk answers just when the cut is over: what it gave is decoded, but not in the deck yet.</summary>
    [Fact]
    public async Task A_place_that_comes_as_it_is_to_be_heard_is_heard_from_its_first_frame()
    {
        await PlayAsync(0.1);
        WaitUntil(() => _output.LeftIn(0) == (30 * Rate) - _heard.Count, "all of it is read");
        using ManualResetEventSlim isDecoded = new(), goesOn = new();
        _engine.Decoded = _ =>
        {
            if (isDecoded.IsSet) return;
            isDecoded.Set();
            goesOn.Wait(TimeSpan.FromSeconds(60));
        };
        var place = TimeSpan.FromSeconds(25);

        _player.Seek(place);
        Assert.True(isDecoded.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken));
        ListenToWhatIsLeft();
        WaitUntil(() => _engine.IsHeldUp, "it waits for that");
        var from = _heard.Count;
        goesOn.Set();

        ListenUntil(() => _heard.Count - from >= Rate, "it plays"); // which checks that its frames follow each other
        Assert.InRange(_heard.Skip(from).First(heard => heard.Gain > 0).Frame, FrameAt(place), FrameAt(place) + 1);
        WaitUntil(() => Math.Abs((_engine.Position - place).TotalSeconds - 1) < 0.05, "the position is that of the sound");
    }

    /// <summary>As when a Hotkey for a seek is held, or the user looks for a file that plays.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Many_commands_in_a_row_wait_only_once_for_a_source_that_is_known_to_hang(bool seeks)
    {
        const int Count = 20;
        await PlayWhatHangsAsync();
        LetHang(_files.Paths[1], -0.1);
        if (!seeks)
        {
            await _player.OpenAsync(_files.Paths[1]);
            ListenUntil(() => _capture.Format == default, "the one before is left, which takes a wait of its own");
            await SettleAsync();
        }

        var waits = new WaitsInVain(_engine.Patience);
        var threads = new ConcurrentBag<Thread>();
        _engine.Starting = threads.Add;
        for (var i = 1; i <= Count; i++)
        {
            if (seeks) _player.Seek(TimeSpan.FromSeconds(i % 20));
            else await _player.OpenAsync(_files.Paths[1]).WaitAsync(Guard, TestContext.Current.CancellationToken);
            await SettleAsync();
            if (i % 2 == 0) ListenToWhatIsLeft(); // else the one before is still to be cut
        }

        if (!seeks)
        {
            Assert.InRange(waits.Total, 1, Count * Patience.TotalMilliseconds / 10); // a tenth for each: it may be another drive
            return;
        }

        Assert.Equal([Patience.TotalMilliseconds], waits.Each);
        WaitUntil(() => threads.Count(thread => thread.IsAlive) <= 2, "no more threads are left than the one that waits for the source and the one that sees to the deck");

        var place = TimeSpan.FromSeconds(7);
        _player.Seek(place);
        await SettleAsync();
        ListenToWhatIsLeft();
        var from = _heard.Count;
        ComeBack();
        ListenUntil(() => _heard.Count - from >= Rate, "it plays");
        Assert.InRange(_heard.Skip(from).First(heard => heard.Gain > 0).Frame, FrameAt(place), FrameAt(place) + 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_place_in_the_crossfade_is_heard_before_the_next_file_starts(bool isPaused)
    {
        var crossfade = new Crossfade(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1));
        await PlayWhatHangsAsync();
        Assert.Null(await _player.PrepareNextAsync(_files.Paths[1], crossfade));
        if (isPaused) Do(player => player.Pause(), PlayerState.Paused);
        var place = TimeSpan.FromSeconds(27);

        _player.Seek(place);
        await SettleAsync();
        _player.LetNextStart(crossfade);
        if (isPaused) Do(player => player.Play(), PlayerState.Playing);
        TakeSilence();
        Assert.Equal((_files.Paths[0], place, 0), (_player.Current.Path, _player.Current.Position, _player.Current.JoinCount));

        ComeBack();

        var taken = new float[480 * 2];
        var first = Array.Empty<float>();
        WaitUntil(() => (first = [.. taken.AsSpan(0, _capture.Drain(taken) * 2)]).Any(sample => sample != 0), "something is heard");
        var loud = Array.FindIndex(first, sample => sample != 0) / 2 * 2;
        Assert.Equal(0, Files.FileOf(first[loud], first[loud + 1]));
        Assert.InRange(Files.FrameOf(first[loud], first[loud + 1]), FrameAt(place), FrameAt(place) + 150); // the next may be in it already, by 1/200 at first, which makes another number of it
        WaitUntil(() => _capture.Drain(taken) >= 0 && _player.Current is { JoinCount: 1 } now && now.Path == _files.Paths[1], "the next has started");
    }

    /// <summary>The device goes on for a while, in which what is left is over, and then gets nothing.</summary>
    private void TakeSilence()
    {
        var taken = new float[480 * 2];
        for (var silence = 0; silence < 100; silence++)
        {
            if (_capture.Drain(taken) > 0) silence = 0;
            else if (silence % 10 == 0) Thread.Sleep(5); // for the player to follow. Asking it whether it has would hold the next file
        }
    }

    [Fact]
    public async Task A_file_that_opens_after_it_was_dropped_is_closed()
    {
        await PlayAsync(0.1);
        using ManualResetEventSlim isOpen = new(), goesOn = new();
        Thread? late = null;
        _engine.Decoded = path =>
        {
            if (path != _files.Paths[1]) return;
            late = Thread.CurrentThread;
            isOpen.Set();
            goesOn.Wait(TimeSpan.FromSeconds(60));
        };
        await _player.OpenAsync(_files.Paths[1]);
        Assert.True(isOpen.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken));
        await _player.OpenAsync(_files.Paths[2]);
        if (OperatingSystem.IsWindows()) Assert.False(IsClosed(_files.Paths[1]));

        goesOn.Set();

        Assert.True(late!.Join(TimeSpan.FromSeconds(20)), "timed out waiting for the late thread");
        if (OperatingSystem.IsWindows()) Assert.True(IsClosed(_files.Paths[1]));
        ListenUntil(() => _last.File == 2, "the other plays");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task So_it_is_with_an_open(bool anotherPlays)
    {
        if (anotherPlays) await PlayAsync(0.1);
        LetHang(_files.Paths[1], -0.1);
        await _player.OpenAsync(_files.Paths[1]);
        ListenToWhatIsLeft();
        await SettleAsync();
        Assert.Null(_player.Current.LastError);

        _fails = true;
        ComeBack();

        WaitUntil(() => _player.Current is { State: PlayerState.Stopped, LastError.Path: { } path } && path == _files.Paths[1], "it has failed");
        Assert.Equal(default, _capture.Format);
    }

    [Fact]
    public async Task A_file_opened_paused_waits_at_its_place_without_its_source()
    {
        LetHang(_files.Paths[1], -0.1);
        var place = TimeSpan.FromSeconds(7);

        var opened = await _player.OpenPausedAsync(_files.Paths[1], place).WaitAsync(Guard, TestContext.Current.CancellationToken);

        Assert.Equal((PlayerState.Paused, place, null, null), (opened.State, opened.Position, opened.OutputLoss, opened.LastError));
        Do(player => player.Play(), PlayerState.Playing);
        await AskAndComeBackAsync(Then.Nothing, file: 1, place);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Closing_does_not_wait_for_a_source_that_never_answers(bool opens)
    {
        if (opens)
        {
            LetHang(_files.Paths[0], -0.1);
            await _player.OpenAsync(_files.Paths[0]);
        }
        else
        {
            await PlayWhatHangsAsync();
            _player.Seek(TimeSpan.FromSeconds(25));
        }

        var waits = new WaitsInVain(_engine.Patience);
        await Task.Run(
            () =>
            {
                _player.Dispose();
                _engine.Dispose();
            },
            TestContext.Current.CancellationToken).WaitAsync(Guard, TestContext.Current.CancellationToken);

        Assert.InRange(waits.Total, 0, 2 * Patience.TotalMilliseconds); // for all that was asked, and for the threads to end
        Assert.Equal(default, _capture.Format);
        ComeBack();
        if (OperatingSystem.IsWindows()) WaitUntil(() => IsClosed(_files.Paths[0]), "the file is closed");
    }

    private static bool IsClosed(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    [Fact]
    public async Task A_pause_is_done_and_play_goes_on_after_any_time_with_what_was_read()
    {
        await PlayWhatHangsAsync();

        Do(player => player.Pause(), PlayerState.Paused);
        Assert.Equal(Rate / 2, ListenToSilence().Length);
        WaitUntil(() => _player.Current.Position == TimeSpan.FromSeconds(0.6), "it is paused there");
        await _player.HoldNextAsync(); // the pause has run to its end
        _time.Advance(TimeSpan.FromMinutes(10));

        Do(player => player.Play(), PlayerState.Playing);
        ListenUntil(() => _last.Gain > 0, "it plays", step: 1);
        Assert.Equal(4800 + (Rate / 2), _last.Frame);
        Listen(10 * Rate);
        Assert.Equal((0, 1f), (_last.File, _last.Gain));

        ComeBack();
        ListenUntil(() => _player.Current.HasEnded, "it has ended");
        Assert.Equal(30 * Rate, _heard.Count(heard => heard.Gain > 0) + 1); // the last of the fade out
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Another_file_starts_without_waiting_for_the_one_that_hangs(bool isPaused)
    {
        await PlayWhatHangsAsync();
        if (isPaused)
        {
            Do(player => player.Pause(), PlayerState.Paused);
            ListenToSilence();
            WaitUntil(() => _player.Current.Position == TimeSpan.FromSeconds(0.6), "it is paused there");
        }

        await _player.OpenAsync(_files.Paths[1]).WaitAsync(Guard, TestContext.Current.CancellationToken);
        if (!isPaused) Assert.Equal(Rate / 2, ListenToSilence().Length);
        ListenUntil(() => _last.Gain > 0, "the other plays", step: 1);

        Assert.Equal((1, 0), (_last.File, _last.Frame));
        WaitUntilRead(Enough);
        ComeBack(heard: 1);
        if (OperatingSystem.IsWindows()) WaitUntil(() => IsClosed(_files.Paths[0]), "the first file is closed");
    }

    [Fact]
    public async Task Another_file_starts_without_waiting_for_a_next_one_that_hangs()
    {
        LetHang(_files.Paths[1], 0.5);
        await PlayFileAsync(0);
        Assert.Equal(4800, Listen(4800).Length);
        Assert.Null(await _player.PrepareNextAsync(_files.Paths[1]));
        WaitUntilItHangs();

        await _player.OpenAsync(_files.Paths[2]).WaitAsync(Guard, TestContext.Current.CancellationToken);
        Assert.Equal(Rate / 2, ListenToSilence().Length);
        ListenUntil(() => _last.Gain > 0, "the other plays", step: 1);

        Assert.Equal((2, 0), (_last.File, _last.Frame));
        ComeBack(heard: 2);
        if (OperatingSystem.IsWindows()) WaitUntil(() => IsClosed(_files.Paths[1]), "the next file is closed");
    }

    /// <summary>The file that has the deck now has read as far as the one before it, and waits too: what that still wrote would come right behind it.</summary>
    [Fact]
    public async Task What_a_dropped_file_reads_late_stays_out_of_the_deck_that_another_has_now()
    {
        const int Reads = 5; // 500 ms
        using ManualResetEventSlim droppedHangs = new(), droppedIsBack = new(), otherHangs = new(), otherIsBack = new();
        Thread? late = null;
        var (ofDropped, ofOther) = (0, 0);
        _engine.Reading = path =>
        {
            if (path == _files.Paths[1] && ++ofDropped > Reads)
            {
                late = Thread.CurrentThread;
                droppedHangs.Set();
                droppedIsBack.Wait(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
            }
            else if (path == _files.Paths[2] && ++ofOther > Reads)
            {
                otherHangs.Set();
                otherIsBack.Wait(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
            }
        };
        try
        {
            await PlayAsync(0.2);
            Assert.Null(await _player.PrepareNextAsync(_files.Paths[1]));
            Assert.True(droppedHangs.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken), "timed out waiting until the next file hangs");
            await _player.OpenAsync(_files.Paths[2]).WaitAsync(Guard, TestContext.Current.CancellationToken);
            ListenToSilence();
            ListenUntil(() => _last.File == 2, "the other plays");
            Assert.True(otherHangs.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken), "timed out waiting until the other hangs");

            droppedIsBack.Set();
            Assert.True(late!.Join(TimeSpan.FromSeconds(20)), "timed out waiting for the late thread"); // it has done all that it does
            otherIsBack.Set();

            ListenUntil(() => _heard.Count(heard => heard.File == 2) >= Rate, "the other was heard past that place"); // which checks that its frames follow each other
            Assert.DoesNotContain(_heard, heard => heard.File == 1);
        }
        finally
        {
            droppedIsBack.Set(); // also when it has failed: else closing waits for them
            otherIsBack.Set();
            _player.Dispose();
        }
    }

    [Fact]
    public async Task A_next_file_that_hangs_is_the_open_one_once_it_is_heard()
    {
        LetHang(_files.Paths[1], 2);
        await PlayBriefAsync(4800);
        Assert.Null(await _player.PrepareNextAsync(_files.Paths[1]));
        WaitUntilItHangs();

        ListenUntil(() => _last.File == 1, "the next plays");

        WaitUntil(() => _player.Current.Path == _files.Paths[1], "the player is at that");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_stop_lets_go_of_the_device_though_the_file_hangs(bool disposes)
    {
        await PlayWhatHangsAsync();
        var disposing = Task.CompletedTask;

        if (disposes)
        {
            using (StartDevice()) disposing = Task.Run(_player.Dispose, TestContext.Current.CancellationToken);
        }
        else
        {
            Do(player => player.Stop(), PlayerState.Stopped);
            Assert.Equal(Rate / 2, ListenToSilence().Length);
        }

        WaitUntil(() => _capture.Format == default, "the output is closed");
        ComeBack();
        await disposing;
        if (disposes) return;
        await _player.OpenAsync(_files.Paths[2]);
        ListenUntil(() => _last.File == 2, "another plays");
    }
}
