using Kitara.Audio;
using Kitara.Audio.Tests;

namespace Kitara.Playback.Tests;

/// <summary>A source that hangs in a read, as a share that is away: what was read ahead plays on, and what the user asks for is done meanwhile.</summary>
public sealed class HangingSourceTests : FadeTestBase
{
    private const int ReadSeconds = 20;

    private readonly ManualResetEventSlim _isBack = new();
    private readonly ManualResetEventSlim _hangs = new();
    private readonly Lock _lock = new();
    private string? _hanging;
    private int _readsLeft;

    public HangingSourceTests(Files files) : base(files)
    {
        _player.SetBufferLength(TimeSpan.FromSeconds(30));
        _engine.Reading = path =>
        {
            lock (_lock)
            {
                if (path != _hanging || _readsLeft-- > 0) return;
            }

            _hangs.Set();
            _isBack.Wait(TimeSpan.FromSeconds(60));
        };
    }

    public override void Dispose()
    {
        _isBack.Set();
        base.Dispose();
    }

    /// <summary>From here on the source of the file hangs once so much of it has been read.</summary>
    private void LetHang(string path, double seconds)
    {
        lock (_lock) (_hanging, _readsLeft) = (path, (int)(seconds * 10)); // 100 ms at a time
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

        await _player.OpenAsync(_files.Paths[1]).WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        if (!isPaused) Assert.Equal(Rate / 2, ListenToSilence().Length);
        ListenUntil(() => _last.Gain > 0, "the other plays", step: 1);

        Assert.Equal((1, 0), (_last.File, _last.Frame));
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

        await _player.OpenAsync(_files.Paths[2]).WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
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
            await _player.OpenAsync(_files.Paths[2]).WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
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
