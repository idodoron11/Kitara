using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Audio.Tests;

/// <summary>A prepared file that starts before the open one ends, measured frame by frame on what the capture output plays.</summary>
public sealed class CrossfadeTests : IDisposable
{
    private const int Rate = 48000;

    private readonly string _folder = TestMedia.TempFolder();
    private readonly CaptureAudioOutput _capture = new();
    private readonly List<float> _heard = [];
    private AudioEngine _engine;
    private int _joins, _ends;

    public CrossfadeTests() => _engine = StartEngine(_capture);

    public void Dispose()
    {
        _engine.Dispose();
        _capture.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private AudioEngine StartEngine(IAudioOutput output, ILogger<AudioEngine>? logger = null)
    {
        var engine = new AudioEngine(output, logger ?? NullLogger<AudioEngine>.Instance);
        engine.Joined += (_, _) => Interlocked.Increment(ref _joins);
        engine.Ended += (_, _) => Interlocked.Increment(ref _ends);
        return engine;
    }

    // ------------------------------------------------------------------ files and listening

    private const float Level = 0.5f; // of every file, on the channels where it is not silent

    /// <summary>A file with a constant level on the left, the right or both, so the gain of two that sound together can be told.</summary>
    private string Write(string name, double seconds, bool left, bool right, int rate = Rate)
    {
        var frame = ((short)(left ? 16384 : 0), (short)(right ? 16384 : 0));
        return TestMedia.WriteWav(_folder, name, rate, (int)Math.Round(seconds * rate), _ => frame);
    }

    /// <summary>Of a file on the left only and of another on the right only.</summary>
    private string Left(double seconds, int rate = Rate, string name = "left.wav") => Write(name, seconds, left: true, right: false, rate);

    private string Right(double seconds, int rate = Rate, string name = "right.wav") => Write(name, seconds, left: false, right: true, rate);

    private static Crossfade Of(double period, double fadeIn = 0.5) => new(TimeSpan.FromSeconds(period), TimeSpan.FromSeconds(fadeIn));

    private void Start(string path)
    {
        Assert.Equal(AudioError.None, _engine.Open(path).Error);
        Assert.Equal(AudioError.None, _engine.Play());
    }

    private async Task FollowWithAsync(string path, Crossfade? crossfade)
    {
        Assert.Equal(AudioError.None, (await _engine.PrepareNextAsync(path)).Error);
        _engine.JoinPrepared(crossfade);
    }

    private void Take(int frames) => _heard.AddRange(AudioEngineTests.Take(_capture, frames));

    private void TakeUntil(Func<bool> condition, string what)
    {
        var buffer = new float[480 * 2];
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"timed out waiting until {what}");
            var got = _capture.Drain(buffer);
            _heard.AddRange(buffer.AsSpan(0, got * 2));
            if (got == 0) Thread.Sleep(1);
        }
    }

    private void TakeToEnd(int ends = 1) => TakeUntil(() => Volatile.Read(ref _ends) == ends, "it has ended");

    /// <summary>What the rule says about frame <paramref name="i"/> of an overlap: the gains of the old and the new file.</summary>
    private static (double Old, double New) Gains(double i, double period, double fadeIn)
    {
        var (old, rising) = (Math.Max(0, 1 - (i / period)), Math.Min(1, i / fadeIn));
        var sum = Math.Max(1, old + rising);
        return (old / sum, rising / sum);
    }

    /// <summary>
    /// What was heard is a file on the left, which from frame <paramref name="start"/> on fades out over
    /// <paramref name="period"/> frames, and one on the right that fades in over <paramref name="fadeIn"/>.
    /// </summary>
    private void AssertCrossfaded(int start, int period, int fadeIn, int length, double tolerance = 1e-5)
    {
        Assert.Equal(length, _heard.Count / 2);
        for (var i = 0; i < length; i++)
        {
            var (old, rising) = i < start ? (1, 0) : Gains(i - start, period, fadeIn);
            Assert.True(
                Math.Abs(_heard[i * 2] - (old * Level)) < tolerance && Math.Abs(_heard[(i * 2) + 1] - (rising * Level)) < tolerance,
                $"frame {i} is ({_heard[i * 2]}, {_heard[(i * 2) + 1]}), not ({old * Level}, {rising * Level})");
        }
    }

    // ------------------------------------------------------------------ what is heard

    /// <summary>The capture output as a device that runs at <paramref name="rate"/>.</summary>
    private sealed class AtRate(CaptureAudioOutput capture, int rate) : ForwardingOutput(capture)
    {
        public override AudioOutputResult Open(AudioFormat format, AudioDevice? device) => base.Open(format with { SampleRate = rate }, device);
    }

    [Fact]
    public async Task With_a_period_of_5_s_a_file_of_3_minutes_gives_way_from_2_55_to_3_00()
    {
        const int Slow = 8000;
        _engine.Dispose();
        _engine = StartEngine(new AtRate(_capture, Slow));
        Start(Left(180, Slow));
        await FollowWithAsync(Right(10, Slow), Of(5));

        Take((175 * Slow) - 1);
        Assert.False(_engine.HasJoined);
        Take(2);
        Assert.True(_engine.HasJoined);
        Assert.Equal(TimeSpan.FromSeconds(10), _engine.FollowJoin()!.Duration);
        Assert.InRange(_engine.Position, TimeSpan.Zero, TimeSpan.FromSeconds(1.0 / Slow)); // that of the new one from now on
        TakeToEnd();

        AssertCrossfaded(175 * Slow, 5 * Slow, Slow / 2, 185 * Slow);
    }

    [Theory]
    [InlineData(1, 0, 0.005)] // never at once
    [InlineData(1, 1, 1)]
    [InlineData(1, 1.5, 1.5)] // longer than the period
    public async Task The_new_file_fades_in_as_long_as_asked(double period, double fadeIn, double expected)
    {
        Start(Left(2));
        await FollowWithAsync(Right(3), Of(period, fadeIn));

        TakeUntil(() => _engine.HasJoined, "it has joined");
        _engine.FollowJoin();
        TakeToEnd();

        AssertCrossfaded(Rate, (int)(period * Rate), (int)(expected * Rate), 4 * Rate);
    }

    [Theory]
    [InlineData(44100, 48000)]
    [InlineData(48000, 22050)]
    [InlineData(96000, 44100)]
    public async Task Files_at_different_rates_crossfade(int first, int second)
    {
        Start(Left(2, first));
        await FollowWithAsync(Right(2, second), Of(1));

        TakeUntil(() => _engine.HasJoined, "it has joined");
        _engine.FollowJoin();
        TakeToEnd();

        AssertCrossfaded(Rate, Rate, Rate / 2, 3 * Rate, tolerance: 1e-3);
    }

    [Fact]
    public async Task A_mono_file_crossfades_into_a_stereo_one()
    {
        // As many samples as a stereo file of half the length, declared as one channel.
        var mono = Write("mono.wav", 1, left: true, right: true);
        var bytes = File.ReadAllBytes(mono);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(22), 1);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(28), Rate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(32), 2);
        File.WriteAllBytes(mono, bytes);
        Start(mono);
        await FollowWithAsync(Right(2), Of(1));

        TakeUntil(() => _engine.HasJoined, "it has joined");
        _engine.FollowJoin();
        TakeToEnd();

        // The mono one is the same on both sides, so their difference is the other alone.
        Assert.Equal(3 * Rate, _heard.Count / 2);
        for (var i = 0; i < 3 * Rate; i++)
        {
            var expected = i < Rate ? 0 : Gains(i - Rate, Rate, Rate / 2).New * Level;
            Assert.Equal(expected, _heard[(i * 2) + 1] - _heard[i * 2], 1e-4);
        }

        Assert.All(_heard.Skip(2 * 2 * Rate), (sample, i) => Assert.Equal(i % 2 == 0 ? 0 : Level, sample)); // the mono one is silent
    }

    // ------------------------------------------------------------------ when the moment is not as expected

    [Fact]
    public async Task A_file_that_is_ready_late_starts_at_once_and_the_old_one_is_silent_at_its_end()
    {
        Start(Left(3));
        Take(2 * Rate);

        await FollowWithAsync(Right(3), Of(2));
        TakeUntil(() => _engine.HasJoined, "it has joined");
        _engine.FollowJoin();
        TakeToEnd();

        AssertCrossfaded(2 * Rate, Rate, Rate / 2, 5 * Rate);
    }

    [Fact]
    public async Task A_file_that_is_ready_after_the_end_starts_then_in_full()
    {
        Start(Left(1));
        TakeToEnd();

        await FollowWithAsync(Right(1), Of(0.5));
        TakeUntil(() => _engine.HasJoined, "it has joined");
        _engine.FollowJoin();
        TakeToEnd(ends: 2);

        Assert.Equal(2 * Rate, _heard.Count / 2);
        Assert.All(_heard.Skip(2 * Rate), (sample, i) => Assert.Equal(i % 2 == 0 ? 0 : Level, sample));
    }

    /// <summary>A tone whose header says that it has another length.</summary>
    private string WithStatedLength(double seconds, double stated)
    {
        var path = EncodedMedia.Write(Path.Combine(_folder, "stated.flac"), "flac", "flac", Rate, (int)(seconds * Rate));
        using var file = new FileStream(path, FileMode.Open) { Position = 22 }; // the low 32 bits of STREAMINFO's count of samples
        Span<byte> samples = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(samples, (int)(stated * Rate));
        file.Write(samples);
        return path;
    }

    /// <summary>What is heard of the tone, on its peaks, as gains with the frames they were heard at.</summary>
    private (int Frame, double Gain)[] GainsOfTone()
    {
        var tone = new float[_heard.Count];
        EncodedMedia.Tone(tone, 0, tone.Length / 2, Rate);
        return [.. Enumerable.Range(0, tone.Length / 2).Where(i => Math.Abs(tone[i * 2]) > 0.15).Select(i => (i, (double)(_heard[i * 2] / tone[i * 2])))];
    }

    /// <summary>Knows when the end of the first file is in its deck, and can keep that from the output until it is let.</summary>
    private sealed class EndWatchingOutput(IAudioOutput inner, bool holds) : ForwardingOutput(inner)
    {
        private readonly ManualResetEventSlim _lets = new(!holds), _reached = new(), _marked = new();

        public override void MarkEndOfStream(int deck, bool isComplete)
        {
            if (deck == 0) _reached.Set();
            if (deck == 0) _lets.Wait(TimeSpan.FromSeconds(20));
            base.MarkEndOfStream(deck, isComplete);
            if (deck == 0) _marked.Set();
        }

        /// <summary>All frames of the file are in its deck, and with <paramref name="isMarked"/> the output knows that.</summary>
        public void WaitForEnd(bool isMarked) => Assert.True((isMarked ? _marked : _reached).Wait(TimeSpan.FromSeconds(20)), "the end is not in the deck");

        public void Let()
        {
            _lets.Set();
            WaitForEnd(isMarked: true);
        }
    }

    private EndWatchingOutput WatchEnd(bool holds)
    {
        var output = new EndWatchingOutput(_capture, holds);
        _engine.Dispose();
        _engine = StartEngine(output);
        return output;
    }

    [Theory]
    [InlineData(3, 4)]
    [InlineData(5, 4)]
    public async Task A_file_that_is_shorter_or_longer_than_it_says_is_faded_out_when_it_ends(double seconds, double stated)
    {
        var output = WatchEnd(holds: false);
        Start(WithStatedLength(seconds, stated));
        await FollowWithAsync(Right(4), Of(2.5)); // from 1.5 s on

        TakeUntil(() => _engine.HasJoined, "it has joined");
        Assert.Equal(TimeSpan.FromSeconds(4), _engine.FollowJoin()!.Duration);
        if (seconds < stated)
        {
            // The deck holds a second, so in real time the end is there long before it is heard.
            TakeUntil(() => _heard.Count / 2 >= (seconds - 0.5) * Rate, "the end is near");
            output.WaitForEnd(isMarked: true);
        }

        TakeToEnd();

        Assert.Equal((int)(5.5 * Rate), _heard.Count / 2);
        var gains = GainsOfTone();
        var end = (int)(Math.Min(seconds, stated) * Rate);
        Assert.All(gains.Where(heard => heard.Frame < 1.5 * Rate), heard => Assert.Equal(1, heard.Gain, 1e-3));
        Assert.All(gains.Where(heard => heard.Frame > end - 480 && heard.Frame < end), heard => Assert.InRange(heard.Gain, 0, 0.02));
        Assert.All(gains.Where(heard => heard.Frame >= end), heard => Assert.Equal(0, heard.Gain, 1e-6));
        // And it only falls, without a step.
        Assert.All(gains.Zip(gains.Skip(1)), pair => Assert.InRange(pair.Second.Gain - pair.First.Gain, -0.01, 0.001));
    }

    [Fact]
    public async Task An_end_that_is_noticed_only_just_before_it_is_heard_fades_out_in_what_is_left()
    {
        var output = WatchEnd(holds: true);
        Start(WithStatedLength(3, 4));
        await FollowWithAsync(Right(4), Of(2.5));
        TakeUntil(() => _engine.HasJoined, "it has joined");
        _engine.FollowJoin();
        TakeUntil(() => _heard.Count / 2 >= 2.9 * Rate, "the end is near");
        output.WaitForEnd(isMarked: false);
        output.Let();
        TakeToEnd();

        Assert.Equal((int)(5.5 * Rate), _heard.Count / 2);
        var gains = GainsOfTone();
        Assert.All(gains.Where(heard => heard.Frame >= 3 * Rate), heard => Assert.Equal(0, heard.Gain, 1e-6));
        Assert.InRange(gains.Last(heard => heard.Frame < 3 * Rate).Gain, 0, 0.005);
        Assert.All(gains.Zip(gains.Skip(1)), pair => Assert.InRange(pair.Second.Gain - pair.First.Gain, -0.01, 0.001));
    }

    [Fact]
    public async Task The_exact_length_of_the_old_file_is_of_no_interest_any_more_once_the_overlap_has_begun()
    {
        var raw = FormatMedia.Create(_folder, ".aac")!;
        var counts = new CountHoldingLogger([raw.Path]);
        _engine.Dispose();
        _engine = StartEngine(_capture, counts);
        var lengths = 0;
        _engine.DurationChanged += (_, _) => Interlocked.Increment(ref lengths);
        Start(raw.Path); // its length is estimated, and the count of it takes longer than it plays
        counts.WaitUntilAllAreHeld();
        await FollowWithAsync(Right(5), Of(1));
        TakeUntil(() => _engine.HasJoined, "it has joined");

        Assert.Equal(TimeSpan.FromSeconds(5), _engine.FollowJoin()!.Duration);
        counts.Release(raw.Path);
        TakeToEnd();
        _engine.Close(); // waits for the count

        Assert.Equal(0, lengths);
    }

    // ------------------------------------------------------------------ what comes after it, and controls meanwhile

    [Fact]
    public async Task The_old_file_closes_once_it_is_silent_and_only_then_another_is_ready_to_follow()
    {
        var first = Left(2);
        Start(first);
        await FollowWithAsync(Right(4), Of(1));
        Take(Rate + 4800);
        _engine.FollowJoin();

        var third = _engine.PrepareNextAsync(Left(2, name: "third.wav"));
        Take(Rate - 4800 - 1);
        await Task.Delay(100, TestContext.Current.CancellationToken); // time to do it wrongly: nothing says that it still waits
        Assert.False(third.IsCompleted); // a third would be heard
        Take(1);
        Assert.Equal(AudioError.None, (await third.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)).Error);
        new FileStream(first, FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose();

        _engine.JoinPrepared(Of(1));
        TakeUntil(() => _engine.HasJoined, "it has joined");
        Assert.Equal("third.wav", Path.GetFileName(_engine.FollowJoin()!.Path));
        TakeToEnd();
        Assert.Equal(6 * Rate, _heard.Count / 2); // 1 s, 1 s of both, 2 s, 1 s of both, 1 s
        Assert.Equal(0, _heard.Zip(_heard.Skip(1)).Where((_, i) => i % 2 == 0).Count(frame => frame.First + frame.Second > Level + 1e-5));
    }

    [Fact]
    public async Task A_new_file_shorter_than_the_overlap_ends_only_when_the_old_one_is_silent()
    {
        Start(Left(3));
        await FollowWithAsync(Right(0.5), Of(2));

        TakeUntil(() => _engine.HasJoined, "it has joined");
        _engine.FollowJoin();
        TakeToEnd();

        Assert.Equal(3 * Rate, _heard.Count / 2);
        Assert.True(_heard[((3 * Rate) - 480) * 2] > 0);
    }

    [Fact]
    public async Task A_held_file_does_not_start_and_can_join_in_another_way()
    {
        Start(Left(2));
        await FollowWithAsync(Right(1), Of(1));
        Take(Rate / 2);
        Assert.True(_engine.HoldJoin());
        _engine.JoinPrepared();
        Take(Rate);
        Assert.False(_engine.HasJoined);
        _engine.JoinPrepared(Of(0.25)); // without being held first

        TakeUntil(() => _engine.HasJoined, "it has joined");
        _engine.FollowJoin();
        TakeToEnd();

        AssertCrossfaded(Rate * 7 / 4, Rate / 4, Rate / 2, Rate * 11 / 4);
    }

    [Theory]
    [InlineData(0.5)] // to before the overlap, which then comes as if nothing had been
    [InlineData(1.5)] // into it: the rest of it
    public async Task After_a_seek_the_crossfade_is_where_the_new_place_leads_to(double seconds)
    {
        Start(Left(2));
        Take(Rate / 4);
        _engine.Seek(TimeSpan.FromSeconds(seconds));
        _heard.Clear();

        await FollowWithAsync(Right(2), Of(1));
        TakeUntil(() => _engine.HasJoined, "it has joined");
        _engine.FollowJoin();
        TakeToEnd();

        var before = Math.Max(0, (int)((1 - seconds) * Rate));
        var period = (int)(Math.Min(1, 2 - seconds) * Rate);
        AssertCrossfaded(before, period, Rate / 2, before + (2 * Rate));
    }

    /// <summary>Plays into an overlap of 1 s, a quarter of it.</summary>
    private async Task PlayIntoAnOverlapAsync()
    {
        Start(Left(2));
        await FollowWithAsync(Right(5), Of(1));
        Take(Rate * 5 / 4);
        _engine.FollowJoin();
        _heard.Clear();
    }

    private void FadeToSilence()
    {
        _engine.FadeOut(TimeSpan.Zero);
        Take(Rate / 200);
        Assert.True(_engine.IsFadedOut);
        Assert.Equal(0, _capture.Drain(new float[2]));
        _heard.Clear();
    }

    [Fact]
    public async Task A_pause_holds_both_files_where_they_are()
    {
        await PlayIntoAnOverlapAsync();
        FadeToSilence();
        Assert.Equal(AudioError.None, _engine.Pause());

        _engine.Play();
        Take(Rate);

        for (var i = 0; i < Rate; i++)
        {
            var (old, rising) = Gains((Rate / 4) + (Rate / 200) + i, Rate, Rate / 2);
            Assert.Equal(old * Level, _heard[i * 2], 1e-5);
            Assert.Equal(rising * Level, _heard[(i * 2) + 1], 1e-5);
        }
    }

    [Fact]
    public async Task After_a_seek_in_the_new_file_the_old_one_is_gone()
    {
        await PlayIntoAnOverlapAsync();
        _engine.PrepareSeek(TimeSpan.FromSeconds(4));
        FadeToSilence();

        _engine.SwitchToPrepared();
        _engine.Play();
        TakeToEnd();

        Assert.Equal(Rate, _heard.Count / 2);
        Assert.All(_heard, (sample, i) => Assert.Equal(i % 2 == 0 ? 0 : Level, sample));
    }

    [Fact]
    public async Task Another_file_opened_during_an_overlap_takes_over_alone()
    {
        await PlayIntoAnOverlapAsync();
        Assert.Equal(AudioError.None, _engine.Prepare(Left(9, name: "dropped.wav")).Error);
        Assert.Equal(AudioError.None, _engine.Prepare(Left(2, name: "third.wav")).Error);
        FadeToSilence();

        _engine.SwitchToPrepared();
        _engine.Play();
        TakeToEnd();

        Assert.Equal(2 * Rate, _heard.Count / 2);
        Assert.All(_heard, (sample, i) => Assert.Equal(i % 2 == 0 ? Level : 0, sample));
        foreach (var path in Directory.GetFiles(_folder)) if (!path.EndsWith("third.wav", StringComparison.Ordinal)) File.Delete(path); // all closed
    }

    // ------------------------------------------------------------------ started when asked to

    [Theory]
    [InlineData(1, 2, 2)]
    [InlineData(2.5, 2, 1.5)] // less is left
    public void A_prepared_file_starts_at_once_and_the_open_one_fades_out_over_the_period_or_what_is_left(double at, double period, double expected)
    {
        Start(Left(4));
        Take((int)(at * Rate));
        Assert.Equal(AudioError.None, _engine.Prepare(Right(5)).Error);

        _engine.CrossfadeToPrepared(Of(period));
        Assert.False(_engine.HasJoined);
        Take(1);
        Assert.True(_engine.HasJoined);
        Assert.Equal(TimeSpan.FromSeconds(5), _engine.FollowJoin()!.Duration);
        TakeToEnd();

        AssertCrossfaded((int)(at * Rate), (int)(expected * Rate), Rate / 2, (int)((at + 5) * Rate));
    }

    [Fact]
    public void After_a_seek_the_place_counts_that_it_led_to()
    {
        Start(Left(8));
        Take(4800);
        _engine.Seek(TimeSpan.FromSeconds(6)); // the output finds out with its next read
        Assert.Equal(AudioError.None, _engine.Prepare(Right(5)).Error);

        _engine.CrossfadeToPrepared(Of(4));
        Take(1);
        _engine.FollowJoin();
        TakeToEnd();

        AssertCrossfaded(4800, 2 * Rate, Rate / 2, 4800 + (5 * Rate));
    }

    [Fact]
    public void After_the_end_of_the_open_file_the_prepared_one_starts_whole()
    {
        Start(Left(1));
        Assert.Equal(AudioError.None, _engine.Prepare(Right(1)).Error);
        TakeToEnd();

        _engine.CrossfadeToPrepared(Of(4));
        TakeUntil(() => _engine.HasJoined, "the other one plays");
        _engine.FollowJoin();
        TakeToEnd(ends: 2);

        AssertCrossfaded(Rate - 1, 1, 1, 2 * Rate); // from one frame to the next
    }

    [Fact]
    public void It_can_be_taken_back_until_it_has_started()
    {
        Start(Left(2));
        Assert.Equal(AudioError.None, _engine.Prepare(Right(2)).Error);

        _engine.CrossfadeToPrepared(Of(1));
        Assert.True(_engine.HoldJoin());
        Take(Rate);
        Assert.False(_engine.HasJoined);
        _engine.CrossfadeToPrepared(Of(1));
        Take(1);

        Assert.False(_engine.HoldJoin());
    }

    [Fact]
    public async Task A_third_file_starts_once_the_first_has_been_cut_short()
    {
        await PlayIntoAnOverlapAsync(); // a quarter of a second of one
        Assert.Equal(AudioError.None, _engine.Prepare(Left(5, name: "third.wav")).Error);
        Assert.Throws<InvalidOperationException>(() => _engine.CrossfadeToPrepared(Of(1)));

        var closed = _engine.EndCrossfadeAsync();
        Take(Rate / 200);
        await closed.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        Assert.Equal(TaskStatus.RanToCompletion, _engine.EndCrossfadeAsync().Status); // nothing is left to end
        _engine.CrossfadeToPrepared(Of(1));
        Take(1);
        _engine.FollowJoin();
        Take(Rate);

        const int Cut = Rate / 200;
        for (var i = 1; i < Cut; i++)
        {
            Assert.InRange(_heard[(i - 1) * 2] - _heard[i * 2], 0, 1.01f * Level / Cut);
            Assert.InRange(_heard[(i * 2) + 1] - _heard[(i * 2) - 1], 0, 1.01f * Level / Cut);
        }

        // The second falls from where its own fade in had come to.
        var reached = ((Rate / 4) + Cut) / (Rate / 2.0);
        for (var i = 0; i < Rate; i++)
        {
            var (old, rising) = (reached * (1 - ((double)i / Rate)), Math.Min(1, i / (Rate / 2.0)));
            var sum = Math.Max(1, old + rising);
            Assert.Equal(rising / sum * Level, _heard[(Cut + i) * 2], 1e-5);
            Assert.Equal(old / sum * Level, _heard[((Cut + i) * 2) + 1], 1e-5);
        }
    }

    [Fact]
    public async Task Closing_during_an_overlap_closes_all_files()
    {
        await PlayIntoAnOverlapAsync();
        _ = _engine.PrepareNextAsync(Left(2, name: "third.wav")); // waits for the first to be silent

        _engine.Close();

        foreach (var path in Directory.GetFiles(_folder)) File.Delete(path);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_endLock")]
    private static extern ref Lock EndLockOf(AudioEngine engine);

    /// <summary>Its producer had found that it is the open one, and was then held up until the overlap was over.</summary>
    [Fact]
    public async Task A_file_that_was_left_has_no_end_however_late_that_is_looked_at()
    {
        var output = new KnowsEnds(_capture);
        _engine.Dispose();
        _engine = StartEngine(output);
        Start(Left(2));
        await FollowWithAsync(Right(5), Of(1));
        Take(Rate * 5 / 4);
        Assert.True(SpinWait.SpinUntil(() => output.HasEnd, TimeSpan.FromSeconds(20)), "all of the first is in its deck");
        await Task.Delay(100, TestContext.Current.CancellationToken); // and the second has filled its own

        lock (EndLockOf(_engine))
        {
            Thread.Sleep(100); // it looks every 5 ms, and now waits for the lock
            _engine.FollowJoin();
            Take(Rate * 3 / 4);
            Assert.False(_capture.IsOverlapping);
        }

        _engine.Close(); // waits for it
        Assert.Equal(0, _ends);
    }

    /// <summary>Knows whether all of the file in the first deck was written.</summary>
    private sealed class KnowsEnds(IAudioOutput inner) : ForwardingOutput(inner)
    {
        public volatile bool HasEnd;

        public override void MarkEndOfStream(int deck, bool isComplete)
        {
            base.MarkEndOfStream(deck, isComplete);
            if (deck == 0) HasEnd = true;
        }
    }

    /// <summary>Its producer had noticed that it failed while it was the open one, and was then held up until it was left.</summary>
    [Fact]
    public async Task A_file_that_was_left_has_no_failure_however_late_that_is_looked_at()
    {
        var output = new BreaksOnce(_capture);
        _engine.Dispose();
        _engine = StartEngine(output);
        var failures = 0;
        _engine.Failed += (_, _) => Interlocked.Increment(ref failures);
        Start(Left(4));
        await FollowWithAsync(Right(5), Of(2));
        Take(Rate * 9 / 4);
        Assert.True(_capture.IsOverlapping);
        Assert.True(SpinWait.SpinUntil(() => output.HasFrames(Rate / 2), TimeSpan.FromSeconds(20)), "timed out waiting for frames");
        output.Breaks = true;
        Take(Rate / 10); // so that there is room to write
        Assert.True(output.IsInWrite.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken), "the first is being written");
        // Nothing is written to the second either while the lock is held, and both are heard until the first is over.
        Assert.True(SpinWait.SpinUntil(() => output.LeftIn(1) >= output.LeftIn(0), TimeSpan.FromSeconds(20)), "the second has less to give than the first");

        lock (EndLockOf(_engine))
        {
            output.GoesOn.Set();
            Assert.True(output.IsBroken.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken), "the first has failed");
            Take((int)output.LeftIn(0)); // all that is before the failure is heard, so that it is due
            Thread.Sleep(100); // it looks at that at once
            output.WasOverlapping = true; // the engine had asked just before the last frame was heard
            _engine.FollowJoin();
            output.WasOverlapping = false;
        }

        _engine.Close(); // waits for it
        Assert.Equal(0, failures);
    }

    /// <summary>Fails one write to the first deck, once the test lets it.</summary>
    private sealed class BreaksOnce(IAudioOutput inner) : ListenedOutput(inner)
    {
        public volatile bool Breaks;

        public volatile bool WasOverlapping;

        public override bool IsOverlapping => WasOverlapping || base.IsOverlapping;

        public ManualResetEventSlim IsInWrite { get; } = new();

        public ManualResetEventSlim GoesOn { get; } = new();

        /// <summary>The producer of the first file has noticed it.</summary>
        public ManualResetEventSlim IsBroken { get; } = new();

        public override int Write(ReadOnlySpan<float> frames, int deck)
        {
            if (!Breaks || deck != 0) return base.Write(frames, deck);
            Breaks = false;
            IsInWrite.Set();
            GoesOn.Wait(TimeSpan.FromSeconds(20));
            throw new IOException("It is broken.");
        }

        public override void MarkEndOfStream(int deck, bool isComplete)
        {
            base.MarkEndOfStream(deck, isComplete);
            if (deck == 0 && !isComplete) IsBroken.Set();
        }
    }

    [Fact]
    public async Task Files_crossfade_on_a_device_that_runs_in_real_time_without_an_underrun()
    {
        using var output = new NullAudioOutput();
        _engine.Dispose();
        var ended = new EndedFiles();
        _engine = StartEngine(output, ended);
        ended.Listen(_engine);
        var path = Left(0.6, 44100);
        Start(path);
        for (var i = 1; i < 5; i++)
        {
            path = Left(0.6, i % 2 == 0 ? 44100 : 48000, $"{i}.wav");
            await FollowWithAsync(path, Of(0.25, 0.1));
            Assert.True(SpinWait.SpinUntil(() => _engine.HasJoined, TimeSpan.FromSeconds(10)));
            Assert.Equal(path, _engine.FollowJoin()!.Path);
        }

        Assert.True(
            SpinWait.SpinUntil(() => ended.Paths.Contains(path), TimeSpan.FromSeconds(10)),
            $"ended: [{string.Join(", ", ended.Paths.Select(Path.GetFileName))}]; the last file is at {_engine.Position}, has ended: {_engine.HasEnded}, overlaps: {output.IsOverlapping}, the output has failed: {output.HasFailed}");
        Assert.Equal(ended.Paths.Distinct(), ended.Paths); // none more than once
        Assert.Equal(0, output.UnderrunFrames);
    }
}
