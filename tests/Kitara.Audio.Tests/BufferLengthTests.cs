using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Audio.Tests;

/// <summary>
/// How far ahead the engine reads, on files whose frames can be told apart. The rate is low, so that half a minute is few frames; the tests take them as fast as they come.
/// </summary>
public sealed class BufferLengthTests : IDisposable
{
    private const int Rate = 8000;
    private const int RampFrames = Rate / 200;
    private const int FramesOfFirst = 70 * Rate; // and of each other file

    private static readonly TimeSpan Long = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Normal = TimeSpan.FromSeconds(1);

    private readonly string _folder = TestMedia.TempFolder();
    private readonly CaptureAudioOutput _capture = new();
    private readonly CaptureDevice _speakers = new(new AudioDevice("1", "Speakers"), Rate);
    private readonly CaptureDevice _headphones = new(new AudioDevice("2", "Headphones"), Rate);
    private readonly SlowOutput _output;
    private readonly AudioEngine _engine;
    private readonly List<int> _heard = []; // the number of each frame, counted through all files
    private readonly List<AudioFailedEventArgs> _failures = [];
    private int _ends;

    public BufferLengthTests()
    {
        _capture.Devices = [_speakers, _headphones];
        _output = new SlowOutput(_capture);
        _engine = new AudioEngine(_output, NullLogger<AudioEngine>.Instance);
        _engine.Ended += (_, _) => Interlocked.Increment(ref _ends);
        _engine.Failed += (_, e) =>
        {
            lock (_failures) _failures.Add(e);
        };
    }

    public void Dispose()
    {
        _output.Stalls = false;
        _engine.Dispose();
        _capture.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    /// <summary>While the source stalls nothing more reaches either deck; and it can break after so many frames.</summary>
    private sealed class SlowOutput(IAudioOutput inner) : ListenedOutput(inner)
    {
        private readonly ThreadLocal<int> _writtenHere = new();
        private int _opened;

        public volatile bool Stalls;

        /// <summary>What this thread wrote. The engine reads ahead on another one.</summary>
        public int WrittenHere => _writtenHere.Value;

        public bool HasNoMemory { get; set; }

        public override DeckResize ResizeDeck(TimeSpan length, int deck) => HasNoMemory && length > Normal ? DeckResize.Failed : base.ResizeDeck(length, deck);

        /// <summary>After so many frames of the first deck nothing of its file can be read.</summary>
        public long BreaksAt { get; set; } = long.MaxValue;

        public int Opened => Volatile.Read(ref _opened);

        public override AudioOutputResult Open(AudioFormat format, AudioDevice? device)
        {
            Interlocked.Increment(ref _opened);
            return base.Open(format, device);
        }

        public override AudioOutputResult Reopen(AudioDevice? device, int sampleRate, bool isExclusive)
        {
            Interlocked.Increment(ref _opened);
            return base.Reopen(device, sampleRate, isExclusive);
        }

        public override int Write(ReadOnlySpan<float> interleavedFrames, int deck)
        {
            var written = Stalls ? 0 : WriteUnlessBroken(interleavedFrames, deck);
            _writtenHere.Value += written;
            return written;
        }

        private int WriteUnlessBroken(ReadOnlySpan<float> interleavedFrames, int deck)
        {
            if (deck != 0) return base.Write(interleavedFrames, deck);
            var left = BreaksAt - ReadPosition(0) - LeftIn(0);
            if (left <= 0) throw new IOException("The disk has gone.");
            return base.Write(interleavedFrames[..((int)Math.Min(interleavedFrames.Length / 2, left) * 2)], deck);
        }
    }

    private const int Digit = 1000;

    /// <param name="number">Its first frame is that of the first file after so many files.</param>
    private string Write(int number = 0) => TestMedia.WriteWav(_folder, $"{number}.wav", Rate, FramesOfFirst, i =>
    {
        var frame = (number * FramesOfFirst) + i;
        return ((short)((frame % Digit) + 1), (short)((frame / Digit) + 1));
    });

    private void Take(int frames)
    {
        var taken = AudioEngineTests.Take(_capture, frames);
        for (var i = 0; i < frames; i++) _heard.Add((int)Math.Round(((taken[(i * 2) + 1] * 32768) - 1) * Digit) + (int)Math.Round(taken[i * 2] * 32768) - 1);
    }

    private static void WaitUntil(Func<bool> condition, string what) => Assert.True(SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(20)), $"timed out waiting until {what}");

    private void WaitUntilFull(int deck = 0, TimeSpan? length = null) =>
        WaitUntil(() => _output.LeftIn(deck) == (long)(length ?? Long).TotalSeconds * Rate, "it is full");

    private void Start(string path)
    {
        Assert.Equal(AudioError.None, _engine.Open(path).Error);
        Assert.Equal(AudioError.None, _engine.Play());
    }

    private void AssertHeardWithoutGap(int frames, int from = 0) => Assert.Equal(Enumerable.Range(from, frames), _heard);

    [Fact]
    public void What_was_read_ahead_outlasts_a_source_that_stalls_for_20_s()
    {
        _engine.BufferLength = Long;
        Start(Write());
        Take(Rate);
        WaitUntilFull();

        _output.Stalls = true;
        Take(20 * Rate);
        Assert.Equal(TimeSpan.FromSeconds(21), _engine.Position);
        _output.Stalls = false;

        WaitUntilFull();
        Take(FramesOfFirst - (21 * Rate));
        WaitUntil(() => Volatile.Read(ref _ends) == 1, "it has ended");
        AssertHeardWithoutGap(FramesOfFirst);
        Assert.Equal(1, _output.Opened);
    }

    [Fact]
    public async Task So_it_does_around_a_join_as_the_next_file_is_read_as_far_ahead()
    {
        _engine.BufferLength = Long;
        Start(Write());
        Assert.Equal(AudioError.None, (await _engine.PrepareNextAsync(Write(1))).Error);
        _engine.JoinPrepared();
        Take(FramesOfFirst - (5 * Rate));
        WaitUntilFull(deck: 1);

        _output.Stalls = true;
        Take(20 * Rate);

        Assert.True(_engine.HasJoined);
        Assert.NotNull(_engine.FollowJoin());
        Assert.Equal(TimeSpan.FromSeconds(15), _engine.Position);
        AssertHeardWithoutGap(FramesOfFirst + (15 * Rate));
    }

    [Fact]
    public async Task The_next_file_takes_no_more_than_a_second_from_the_disk_while_the_open_one_still_reads()
    {
        _engine.BufferLength = Long;
        Start(Write());
        Assert.Equal(AudioError.None, (await _engine.PrepareNextAsync(Write(1))).Error);
        _engine.JoinPrepared();
        WaitUntilFull();
        WaitUntilFull(1, Normal);
        Thread.Sleep(50); // time enough to read more
        WaitUntilFull(1, Normal);

        Take(FramesOfFirst - (30 * Rate) + 1); // so that all of the first is read
        WaitUntilFull(1);
        Take(35 * Rate);
        AssertHeardWithoutGap(FramesOfFirst + (5 * Rate) + 1);
    }

    [Fact]
    public void Without_memory_for_a_long_buffer_the_file_plays_on_as_before_and_the_log_says_so_once()
    {
        var logger = new ListLogger<AudioEngine>();
        _output.HasNoMemory = true;
        using var engine = new AudioEngine(_output, logger);
        Assert.Equal(AudioError.None, engine.Open(Write()).Error);
        Assert.Equal(AudioError.None, engine.Play());
        engine.BufferLength = Long;

        Take(3 * Rate);

        AssertHeardWithoutGap(3 * Rate);
        WaitUntil(() => logger.Entries.Any(entry => entry.Message.Contains("not enough memory to read 30 s", StringComparison.Ordinal)), "it is logged");
        WaitUntilFull(length: Normal);
        Assert.Single(logger.Entries, entry => entry.Message.Contains("not enough memory to read 30 s", StringComparison.Ordinal));
    }

    [Fact]
    public void A_file_starts_before_the_long_buffer_is_full()
    {
        _engine.BufferLength = Long;

        Assert.Equal(AudioError.None, _engine.Open(Write()).Error);

        Assert.InRange(_output.WrittenHere, Rate, Rate + (Rate / 10)); // that is what the open took time for: a second, however far the engine reads by itself meanwhile
        Assert.Equal(AudioError.None, _engine.Play());
        Take(Rate);
        AssertHeardWithoutGap(Rate);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_change_while_it_plays_is_not_heard_and_the_device_stays_open(bool isExclusive)
    {
        if (isExclusive) (_engine.OutputDevice, _engine.OutputIsExclusive) = (_headphones.Device, true);
        Start(Write());
        Take(Rate / 2);
        WaitUntilFull(length: Normal);

        _engine.BufferLength = Long;
        for (var i = 0; i < 100; i++) Take(RampFrames);
        WaitUntilFull();
        _engine.BufferLength = Normal;
        Take(29 * Rate - 100);
        Assert.InRange(_output.LeftIn(0), 0, Rate + 100 + (Rate / 10)); // it was given nothing more, but for what was on its way
        Take(200);
        WaitUntilFull(length: Normal);
        _engine.BufferLength = TimeSpan.FromSeconds(2);
        WaitUntilFull(length: TimeSpan.FromSeconds(2));

        var expected = _heard.Count;
        Assert.Equal(TimeSpan.FromSeconds((double)expected / Rate), _engine.Position);
        AssertHeardWithoutGap(expected);
        Assert.Equal(1, _output.Opened);
        Assert.Equal(isExclusive, _capture.Format.IsExclusive);
    }

    [Fact]
    public async Task The_other_deck_gets_long_and_short_again_too()
    {
        Start(Write());
        Assert.Equal(AudioError.None, (await _engine.PrepareNextAsync(Write(1))).Error);
        _engine.JoinPrepared();
        WaitUntilFull(1, Normal);
        _engine.BufferLength = Long;
        Take(41 * Rate); // so that all of the first is read, and the next goes on
        WaitUntilFull(1);

        _engine.DropPrepared();
        _engine.BufferLength = Normal;
        Assert.Equal(AudioError.None, (await _engine.PrepareNextAsync(Write(1))).Error);
        _engine.JoinPrepared();
        WaitUntilFull(1, Long + Normal); // what was dropped counts until the deck is read
        Thread.Sleep(50); // time enough to give more
        WaitUntilFull(1, Long + Normal);

        Take(FramesOfFirst - (40 * Rate));
        AssertHeardWithoutGap(FramesOfFirst + Rate);
    }

    [Fact]
    public void A_seek_while_it_is_full_drops_all_of_it_at_once()
    {
        _engine.BufferLength = Long;
        Start(Write());
        Take(Rate);
        WaitUntilFull();

        _engine.PrepareSeek(TimeSpan.FromSeconds(60));
        _engine.FadeOut(TimeSpan.Zero);
        Assert.Equal(RampFrames, _capture.Drain(new float[Rate * 2]));
        _output.Stalls = true;
        _engine.SwitchToPrepared();
        Assert.Equal(AudioError.None, _engine.Play());
        _heard.Clear();
        Take(Rate / 10); // which are there though the source gives nothing

        AssertHeardWithoutGap(Rate / 10, from: 60 * Rate);
        _output.Stalls = false;
        Take((10 * Rate) - (Rate / 10));
        WaitUntil(() => Volatile.Read(ref _ends) == 1, "it has ended");
        AssertHeardWithoutGap(10 * Rate, from: 60 * Rate);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(30)]
    public void A_file_that_breaks_plays_as_far_as_it_was_read_and_fails_only_then(int seconds)
    {
        const int BreaksAt = 32 * Rate;
        _output.BreaksAt = BreaksAt;
        _engine.BufferLength = TimeSpan.FromSeconds(seconds);
        Start(Write());
        Take(BreaksAt - (Rate / 2));
        WaitUntil(() => _output.HasFrames(int.MaxValue), "it has broken");
        Thread.Sleep(50); // time enough to say so too early
        Assert.Empty(_failures);

        AssertHeardWithoutGap(_heard.Count);
        var last = AudioEngineTests.Take(_capture, Rate / 2);
        WaitUntil(() => _failures.Count == 1, "it has failed");
        Assert.Equal(TimeSpan.FromSeconds(32), _engine.Position);
        Assert.Equal(0, _ends);
        // It ends without a click.
        Assert.True(last[^2] == 0 && last[^1] == 0 && last[^(RampFrames * 2)] != 0);
    }

    [Fact]
    public void A_file_that_has_broken_but_is_still_heard_goes_on_with_another_device_as_far_as_before()
    {
        const int BreaksAt = 20 * Rate;
        _output.BreaksAt = BreaksAt;
        _engine.BufferLength = Long;
        Start(Write());
        Take(Rate);
        WaitUntil(() => _output.HasFrames(int.MaxValue), "it has broken");

        _output.BreaksAt = BreaksAt - Rate - RampFrames; // the same place, as the other device's frames start at 0
        _output.Listen = () => _capture.Drain(new float[RampFrames * 2]);
        _engine.OutputDevice = _headphones.Device;
        Assert.Equal(AudioError.None, _engine.ReopenOutput());
        _output.Listen = null;
        _heard.Clear();
        AudioEngineTests.Take(_capture, RampFrames); // it comes back
        Take(17 * Rate);

        AssertHeardWithoutGap(17 * Rate, from: Rate + (2 * RampFrames));
        Assert.Empty(_failures);
        AudioEngineTests.Take(_capture, (2 * Rate) - (2 * RampFrames));
        WaitUntil(() => _failures.Count == 1, "it has failed");
        Assert.Equal(TimeSpan.FromSeconds(20), _engine.Position);
    }

    [Fact]
    public void Two_seeks_on_a_slow_source_leave_no_click_when_what_is_left_runs_out()
    {
        var path = TestMedia.WriteWav(_folder, "level.wav", Rate, 20 * Rate, _ => (16384, 16384));
        Start(path);
        _output.Stalls = true;
        _engine.PrepareSeek(TimeSpan.FromSeconds(5));
        _engine.FadeOut(TimeSpan.Zero);
        Assert.Equal(RampFrames, _capture.Drain(new float[Rate * 2]));
        _engine.SwitchToPrepared();
        Assert.Equal(AudioError.None, _engine.Play());
        _engine.PrepareSeek(TimeSpan.FromSeconds(10)); // only 100 ms are there of the first

        var heard = AudioEngineTests.Take(_capture, Rate / 10);

        Assert.Equal(0.5f, heard[^((RampFrames + 1) * 2)]);
        Assert.Equal(0, heard[^2]);
        for (var i = 2; i < heard.Length; i++) Assert.InRange(heard[i - 2] - heard[i], 0, 0.5f * 1.01f / RampFrames);
    }

    [Fact]
    public void Closing_ends_the_filling_at_once()
    {
        _engine.BufferLength = Long;
        Start(Write());

        _engine.Close();

        Assert.Equal(default, _capture.Format);
        Start(Write(1));
        Take(Rate);
        AssertHeardWithoutGap(Rate, from: FramesOfFirst);
    }

    [Fact]
    public void The_buffer_is_never_shorter_than_a_second() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => _engine.BufferLength = TimeSpan.FromSeconds(0.9));
}
