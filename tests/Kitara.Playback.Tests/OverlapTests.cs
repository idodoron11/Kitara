using Kitara.Audio;
using Kitara.Audio.Tests;
using Kitara.Settings.Tests;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Playback.Tests;

/// <summary>
/// The player while two files are heard at once, the old one on the left only and the new one on the
/// right only: a command then must leave the right one playing, without a click on either side.
/// </summary>
public sealed class OverlapTests : IDisposable
{
    private const int Rate = 48000;
    private const float Level = 0.5f;
    private const int Start = 1 * Rate; // of the overlap
    private const int Length = 2 * Rate; // of the old file
    private static readonly Crossfade Overlap = new(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(0.5));

    /// <summary>The most that one side may change from a frame to the next: a cut of 5 ms, during the fades of a crossfade.</summary>
    private const float Steepest = Level * 1.1f / (Rate / 200);

    private readonly string _folder = TestMedia.TempFolder();
    private readonly CaptureAudioOutput _capture = new();
    private readonly AudioEngine _engine;
    private readonly CountingEngine _counting;
    private readonly FakeTime _time = new();
    private readonly Player _player;
    private readonly SnapshotRecorder _recorder;
    private readonly string _old, _new, _other;
    private readonly List<(float Left, float Right)> _heard = [];

    public OverlapTests()
    {
        _engine = new AudioEngine(_capture, NullLogger<AudioEngine>.Instance);
        _counting = new CountingEngine(_engine);
        _player = new Player(_counting, NullLogger<Player>.Instance, _time);
        _recorder = new SnapshotRecorder(_player);
        _old = Write("old.wav", 2, 1, 0);
        _new = Write("new.wav", 8, 0, 1);
        _other = Write("other.wav", 8, 1, 1);
    }

    public void Dispose()
    {
        _recorder.Dispose();
        _player.Dispose();
        _engine.Dispose();
        _capture.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    /// <summary>Counts how often a prepared file was let start by itself.</summary>
    private sealed class CountingEngine(IAudioEngine inner) : ForwardingEngine(inner)
    {
        private int _lets;

        public int Lets => Volatile.Read(ref _lets);

        public override void JoinPrepared(Crossfade? crossfade)
        {
            base.JoinPrepared(crossfade);
            Interlocked.Increment(ref _lets);
        }
    }

    /// <summary>A file at one level on the sides where it is not silent, which it rises to in its first 10 ms.</summary>
    private string Write(string name, int seconds, int left, int right) => TestMedia.WriteWav(_folder, name, Rate, seconds * Rate, i =>
    {
        var level = (int)(16384 * Math.Min(1, i / 480.0));
        return ((short)(left * level), (short)(right * level));
    });

    // The frames come as fast as they are taken, not in real time. So what the player is asked has to reach it before
    // the test listens on: else a thread that is held up for a moment finds the whole overlap over.
    private void Listen(int frames)
    {
        var buffer = new float[frames * 2];
        var got = _capture.Drain(buffer);
        for (var i = 0; i < got; i++) _heard.Add((buffer[i * 2], buffer[(i * 2) + 1]));
        if (got == 0) Thread.Sleep(1);
    }

    private void ListenUntil(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"timed out waiting until {what}; the player: {_player.Current}, heard {_heard.Count}");
            Listen(48);
        }
    }

    private void ListenTo(int frame) => ListenUntil(() => _heard.Count >= frame, $"{frame} frames are heard");

    private void WaitUntil(Func<bool> condition, string what) =>
        Assert.True(SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(20)), $"timed out waiting until {what}; the player: {_player.Current}");

    /// <summary>Plays the old file until <paramref name="seconds"/> of the overlap with the new one are over.</summary>
    private async Task PlayIntoOverlapAsync(double seconds = 0.4)
    {
        await _player.OpenAsync(_old);
        Assert.Null(await _player.PrepareNextAsync(_new, Overlap));
        ListenTo(Start + (int)(seconds * Rate));
        WaitUntil(() => _player.Current.Path == _new, "the new one is the open one");
    }

    private void AssertNoClick()
    {
        for (var i = 1; i < _heard.Count; i++)
        {
            var (before, now) = (_heard[i - 1], _heard[i]);
            Assert.True(
                Math.Abs(now.Left - before.Left) <= Steepest && Math.Abs(now.Right - before.Right) <= Steepest,
                $"a click at frame {i}: from {before} to {now}");
        }
    }

    /// <summary>Within 16-bit rounding of <paramref name="left"/> and <paramref name="right"/>, as gains.</summary>
    private static void AssertGains((float Left, float Right) heard, double left, double right)
    {
        Assert.Equal(left * Level, heard.Left, 1e-3);
        Assert.Equal(right * Level, heard.Right, 1e-3);
    }

    [Fact]
    public async Task The_new_file_is_the_open_one_from_the_start_of_the_overlap()
    {
        await PlayIntoOverlapAsync(0.01);

        Assert.Equal((PlayerState.Playing, TimeSpan.FromSeconds(8), 1), (_player.Current.State, _player.Current.Duration, _player.Current.JoinCount));
        Assert.InRange(_player.Current.Position, TimeSpan.Zero, TimeSpan.FromSeconds(0.1));
        ListenTo(Start + (Rate / 2));
        AssertGains(_heard[Start + (Rate / 4)], 0.6, 0.4); // 0.75 and 0.5, divided by their sum
        ListenTo(Length + Rate);
        AssertGains(_heard[Start - 1], 1, 0);
        AssertGains(_heard[Length], 0, 1);
        AssertNoClick();
        Assert.DoesNotContain(_recorder.Seen, seen => seen.Snapshot.HasEnded);
    }

    [Fact]
    public async Task A_pause_fades_both_out_and_play_goes_on_with_both()
    {
        _player.SetSmoothFades(false); // shorter ones, that end well within the overlap
        await PlayIntoOverlapAsync(0.1);
        _player.Pause();
        WaitUntil(() => _player.Current.State == PlayerState.Paused, "it fades out");
        ListenUntil(() => _heard[^1] == (0, 0), "it is silent");
        WaitUntil(() => _capture.IsFadedOut, "it is paused");
        _player.Play();
        ListenUntil(() => _heard[^1] != (0, 0), "it plays again");
        ListenTo(_heard.Count + (Rate / 5));

        // As far on in the overlap as the new file is, now that the fade in is over.
        var overlap = _engine.Position.TotalSeconds;
        var (old, rising) = (1 - overlap, Math.Min(1, overlap / 0.5));
        AssertGains(_heard[^1], old / (old + rising), rising / (old + rising));
        ListenTo(_heard.Count + Rate);
        AssertGains(_heard[^1], 0, 1);
        AssertNoClick();
    }

    [Fact]
    public async Task A_stop_fades_both_out()
    {
        await PlayIntoOverlapAsync();

        _player.Stop();
        WaitUntil(() => _player.Current.State == PlayerState.Stopped, "it fades out");
        ListenUntil(() => _heard[^1] == (0, 0), "it is silent");

        AssertNoClick();
        Assert.Equal((0, 0), _heard[^1]);
        Assert.False(_recorder.Seen[^1].Snapshot.HasEnded);
    }

    [Fact]
    public async Task Another_file_takes_over_from_both()
    {
        await PlayIntoOverlapAsync();

        await _player.OpenAsync(_other);
        ListenTo(Length + Rate);

        AssertNoClick();
        AssertGains(_heard[^1], 1, 1);
        Assert.Equal((PlayerState.Playing, _other), (_player.Current.State, _player.Current.Path));
    }

    [Fact]
    public async Task A_seek_is_one_in_the_new_file_and_ends_the_old_one()
    {
        await PlayIntoOverlapAsync();

        _player.Seek(TimeSpan.FromSeconds(5));
        WaitUntil(() => _player.Current.Position == TimeSpan.FromSeconds(5), "the place is found");
        ListenUntil(() => _heard[^1] == (0, Level), "only the new one is heard");

        Assert.True(_heard.Count < Length - 4800, "the old one was heard to its end");
        AssertNoClick();
        Assert.Equal(_new, _player.Current.Path);
        WaitUntil(() => _player.Current.Position > TimeSpan.FromSeconds(5), "it plays there");
    }

    [Fact]
    public async Task Volume_and_mute_scale_both()
    {
        _player.SetVolume(0.5);
        await PlayIntoOverlapAsync();
        var overlap = (_heard.Count - 1 - Start) / (double)Rate;
        var (old, rising) = (1 - overlap, overlap / 0.5);
        AssertGains(_heard[^1], 0.5 * old / (old + rising), 0.5 * rising / (old + rising));

        _player.SetVolume(0);
        ListenTo(_heard.Count + (Rate / 5));
        Assert.Equal((0, 0), _heard[^1]);
        _player.SetVolume(1);
        ListenTo(Length + 480);

        AssertGains(_heard[^1], 0, 1);
        AssertNoClick();
    }

    [Fact]
    public async Task The_file_after_the_new_one_is_ready_once_the_old_one_is_silent()
    {
        await PlayIntoOverlapAsync();

        var ready = _player.PrepareNextAsync(_other, Overlap);
        ListenTo(Length - 480);
        Assert.False(ready.IsCompleted);
        ListenTo(Length);
        WaitUntil(() => ready.IsCompleted, "it is ready");
        Assert.Null(await ready);
        ListenTo(Start + (8 * Rate));

        AssertNoClick();
        AssertGains(_heard[Start + (7 * Rate) - 1], 0, 1);
        AssertGains(_heard[Start + (7 * Rate) + (Rate / 2)], 2 / 3.0, 1); // 0.5 of one that is not on the left, and all of one on both sides
        WaitUntil(() => _player.Current.Path == _other, "it plays");
    }

    [Fact]
    public async Task A_file_shorter_than_two_periods_that_began_in_an_overlap_overlaps_the_next_for_what_is_left_of_it()
    {
        // It is long enough to have the next one prepared, but there is no room for that until the old one is silent.
        var brief = Write("brief.wav", 5, 0, 1);
        var crossfade = new Crossfade(TimeSpan.FromSeconds(1.5), TimeSpan.Zero);
        var next = new Crossfade(TimeSpan.FromSeconds(4), TimeSpan.Zero);
        await _player.OpenAsync(_old);
        Assert.Null(await _player.PrepareNextAsync(brief, crossfade));
        const int Begun = Length - (Rate * 3 / 2), Due = Begun + Rate, Ends = Begun + (5 * Rate);
        ListenTo(Begun + 480);
        WaitUntil(() => _player.Current.Path == brief, "it plays");

        var ready = _player.PrepareNextAsync(Write("last.wav", 8, 1, 0), next);
        ListenTo(Length - 480);
        Assert.True(_heard.Count > Due && !ready.IsCompleted);
        ListenTo(Length);
        WaitUntil(() => ready.IsCompleted, "there is room for it");
        ListenTo(Ends + Rate);

        AssertNoClick();
        var start = _heard.FindIndex(Length, heard => heard.Left > 0);
        Assert.InRange(start, Length, Ends - 1);
        AssertGains(_heard[(start + Ends) / 2], 2 / 3.0, 1 / 3.0); // all of the new one and half of the old, divided by their sum
        AssertGains(_heard[Ends], 1, 0);
    }

    [Fact]
    public async Task A_next_file_that_is_held_until_the_overlap_has_begun_has_the_rest_of_it()
    {
        await _player.OpenAsync(_old);
        Assert.Null(await _player.PrepareNextAsync(_new, Overlap));
        await _player.HoldNextAsync();
        ListenTo(Start + (Rate / 2));
        Assert.Equal((Level, 0f), _heard[^1]);

        var lets = _counting.Lets;
        _player.LetNextStart(Overlap);
        WaitUntil(() => _counting.Lets > lets, "it may start");
        ListenTo(Length + Rate);

        AssertNoClick();
        var start = _heard.FindIndex(heard => heard.Right > 0);
        Assert.InRange(start, Start + (Rate / 2), Start + (Rate * 3 / 4));
        var (old, rising) = (0.5, Math.Min(1, (Length - start) / 2.0 / (Rate / 2))); // halfway through what is left
        AssertGains(_heard[(start + Length) / 2], old / Math.Max(1, old + rising), rising / Math.Max(1, old + rising));
        AssertGains(_heard[start + (Rate / 2)], 0, 1);
    }

    [Fact]
    public async Task A_next_file_that_cannot_open_leaves_the_old_one_whole()
    {
        await _player.OpenAsync(_old);
        Assert.NotNull(await _player.PrepareNextAsync(_new + ".gone", Overlap));

        ListenUntil(() => _player.Current.HasEnded, "it has ended");

        Assert.Equal(Length, _heard.Count);
        Assert.All(_heard.Skip(480), heard => Assert.Equal((Level, 0f), heard));
    }
}
