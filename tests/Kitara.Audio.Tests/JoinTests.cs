using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Audio.Tests;

/// <summary>A prepared file that starts by itself where the open one ends, measured on what the capture output plays.</summary>
public sealed class JoinTests : IDisposable
{
    /// <summary>Of each half of the tone that is cut in two, at 44.1 kHz: 113 CD sectors, and not a zero crossing.</summary>
    private const int HalfFrames = 66_444;

    private const double Limit = -60; // dBFS, on what the joined sound may differ from an unbroken tone

    private readonly string _folder = TestMedia.TempFolder();

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    // ------------------------------------------------------------------ what is heard

    /// <summary>The capture output as a device that runs at <paramref name="rate"/>.</summary>
    private sealed class AtRate(CaptureAudioOutput capture, int rate) : ForwardingOutput(capture)
    {
        public override AudioOutputResult Open(AudioFormat format, AudioDevice? device) => base.Open(format with { SampleRate = rate }, device);
    }

    /// <summary>Plays the files one after the other, each joining the one before, and returns all that is heard.</summary>
    private static async Task<float[]> PlayJoinedAsync(int rate, params string[] paths)
    {
        using var capture = new CaptureAudioOutput();
        using var engine = new AudioEngine(new AtRate(capture, rate), NullLogger<AudioEngine>.Instance);
        var joins = 0;
        engine.Joined += (_, _) => Interlocked.Increment(ref joins);
        Assert.Equal(AudioError.None, engine.Open(paths[0]).Error);
        Assert.Equal(AudioError.None, engine.Play());
        var heard = new List<float>();
        for (var i = 1; i < paths.Length; i++)
        {
            Assert.Equal(AudioError.None, (await engine.PrepareNextAsync(paths[i])).Error);
            engine.JoinPrepared();
            await DrainUntilAsync(capture, heard, () => Volatile.Read(ref joins) == i);
            Assert.False(engine.HasEnded);
            Assert.Equal(paths[i], engine.FollowJoin()!.Path);
        }

        heard.AddRange(AudioEngineTests.PlayToEnd(engine, capture));
        Assert.Equal(paths.Length - 1, joins);
        return [.. heard];
    }

    private static async Task DrainUntilAsync(CaptureAudioOutput capture, List<float> heard, Func<bool> until)
    {
        var buffer = new float[480 * 2];
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!until())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out");
            var got = capture.Drain(buffer);
            heard.AddRange(buffer.AsSpan(0, got * 2));
            if (got == 0) await Task.Delay(1, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>How far, at most, frames <paramref name="from"/> up to <paramref name="to"/> are from the unbroken tone, in dBFS.</summary>
    private static double Residual(float[] heard, int from, int to, int rate)
    {
        var tone = new float[(to - from) * 2];
        EncodedMedia.Tone(tone, from, to - from, rate);
        var peak = 0f;
        for (var i = 0; i < tone.Length; i++) peak = Math.Max(peak, Math.Abs(heard[(from * 2) + i] - tone[i]));
        return 20 * Math.Log10(peak);
    }

    private string Tone(string name, string muxer, string encoder, int rate, int frames, long first = 0, long bitRate = 0) =>
        EncodedMedia.Write(Path.Combine(_folder, name), muxer, encoder, rate, frames, bitRate, first: first);

    private static string Committed(string name) => Path.Combine(AppContext.BaseDirectory, "Media", "Committed", name);

    [Theory]
    [InlineData(44100)] // bit for bit
    [InlineData(48000)] // and resampled
    [InlineData(88200)]
    [InlineData(96000)]
    [InlineData(192000)]
    public async Task A_tone_cut_into_two_flac_files_plays_as_if_it_were_one(int rate)
    {
        var first = Tone("1.flac", "flac", "flac", 44100, HalfFrames);
        var second = Tone("2.flac", "flac", "flac", 44100, HalfFrames, first: HalfFrames);

        var heard = await PlayJoinedAsync(rate, first, second);

        Assert.Equal(2L * HalfFrames * rate / 44100, heard.Length / 2);
        Assert.InRange(Residual(heard, rate / 4, heard.Length / 2, rate), -200, Limit);
    }

    [Theory]
    [InlineData(44100)]
    [InlineData(48000)]
    public async Task A_tone_cut_into_two_mp3_files_with_a_lame_tag_plays_as_if_it_were_one(int rate)
    {
        var heard = await PlayJoinedAsync(rate, Committed("split-1.mp3"), Committed("split-2.mp3"));

        Assert.Equal(2L * HalfFrames * rate / 44100, heard.Length / 2);
        // Without the edges of the whole, where LAME heard the tone begin and end.
        Assert.InRange(Residual(heard, rate / 4, (heard.Length / 2) - (rate / 4), rate), -200, Limit);
    }

    [Theory]
    [InlineData("m4a", "ipod", "aac", 44100, -35, -50)]
    [InlineData("opus", "ogg", "opus", 48000, -25, -25)]
    [InlineData("webm", "webm", "opus", 48000, -25, -25)]
    public async Task Aac_and_opus_files_join_without_what_their_encoder_added(string extension, string muxer, string encoder, int rate, double atJoin, double after)
    {
        // Each half is encoded on its own, so what an encoder does at the edge of a file is heard: the limits are how near
        // these encoders come to the tone. Padding left in would shift the second half by hundreds of frames.
        var frames = rate * 11 / 10;
        var first = Tone("1." + extension, muxer, encoder, rate, frames, bitRate: 256_000);
        var second = Tone("2." + extension, muxer, encoder, rate, frames, first: frames, bitRate: 256_000);

        var heard = await PlayJoinedAsync(rate, first, second);

        Assert.Equal(2 * frames, heard.Length / 2);
        Assert.InRange(Residual(heard, frames - 1000, frames + 1000, rate), -200, atJoin);
        Assert.InRange(Residual(heard, frames + 1000, frames * 3 / 2, rate), -200, after);
    }

    [Theory]
    [InlineData(44100, 48000)]
    [InlineData(48000, 44100)]
    [InlineData(96000, 44100)]
    public async Task Files_at_different_rates_join(int firstRate, int secondRate)
    {
        // 1.5 s each.
        var first = Tone("1.flac", "flac", "flac", firstRate, firstRate * 3 / 2);
        var second = Tone("2.flac", "flac", "flac", secondRate, secondRate * 3 / 2, first: secondRate * 3 / 2);

        var heard = await PlayJoinedAsync(48000, first, second);

        Assert.Equal(3 * 48000, heard.Length / 2);
        Assert.InRange(Residual(heard, 12_000, heard.Length / 2, 48000), -200, Limit);
    }

    [Fact]
    public async Task A_file_joins_itself_again_and_again_also_when_it_is_short()
    {
        var path = Tone("whole periods.flac", "flac", "flac", 48000, 4800);

        var heard = await PlayJoinedAsync(48000, [.. Enumerable.Repeat(path, 20)]);

        Assert.Equal(20 * 4800, heard.Length / 2);
        Assert.InRange(Residual(heard, 0, heard.Length / 2, 48000), -200, Limit);
    }

    // ------------------------------------------------------------------ when and whether it joins

    /// <summary>The file after the first breaks once its first frames are in the deck.</summary>
    private sealed class BreaksInTheNext(IAudioOutput inner) : ForwardingOutput(inner)
    {
        public override int Write(ReadOnlySpan<float> interleavedFrames, int deck) =>
            deck == 1 ? throw new InvalidOperationException("damaged from here on") : base.Write(interleavedFrames, deck);
    }

    private sealed class Playing : IDisposable
    {
        private readonly List<float> _heard = [];
        private int _joins, _ends;

        public Playing(string path, Func<IAudioOutput, IAudioOutput>? wrap = null)
        {
            Output = new CaptureAudioOutput();
            Engine = new AudioEngine(wrap is null ? Output : wrap(Output), NullLogger<AudioEngine>.Instance);
            Engine.Joined += (_, _) => Interlocked.Increment(ref _joins);
            Engine.Ended += (_, _) => Interlocked.Increment(ref _ends);
            Assert.Equal(AudioError.None, Engine.Open(path).Error);
            Assert.Equal(AudioError.None, Engine.Play());
        }

        public CaptureAudioOutput Output { get; }

        public AudioEngine Engine { get; }

        public int Joins => Volatile.Read(ref _joins);

        public int Ends => Volatile.Read(ref _ends);

        public IReadOnlyList<float> Heard => _heard;

        public async Task PrepareAsync(string path)
        {
            Assert.Equal(AudioError.None, (await Engine.PrepareNextAsync(path)).Error);
            Engine.JoinPrepared();
        }

        public Task DrainUntilAsync(Func<bool> until) => JoinTests.DrainUntilAsync(Output, _heard, until);

        public void Take(int frames) => _heard.AddRange(AudioEngineTests.Take(Output, frames));

        public void Dispose()
        {
            Engine.Dispose();
            Output.Dispose();
        }
    }

    /// <summary>A constant level instead of a tone, so what is heard says which file it is.</summary>
    private string Level(string name, int frames, short level)
    {
        var path = TestMedia.WriteToneWav(_folder, name, 48000, frames);
        var bytes = File.ReadAllBytes(path);
        for (var at = 44; at < bytes.Length; at += 2) BitConverter.TryWriteBytes(bytes.AsSpan(at), level);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private const short LevelA = 8192, LevelB = 16384;

    private static void AssertHeard(IReadOnlyList<float> heard, int ofA, int ofB)
    {
        Assert.Equal((ofA * 2, ofB * 2, heard.Count), (heard.Count(sample => sample == LevelA / 32768f), heard.Count(sample => sample == LevelB / 32768f), (ofA + ofB) * 2));
        Assert.Equal(heard.Order(), heard);
    }

    [Fact]
    public async Task The_position_goes_on_in_the_new_file_once_the_join_is_followed()
    {
        using var playing = new Playing(Level("a.wav", 24_000, LevelA));
        await playing.PrepareAsync(Level("b.wav", 48_000, LevelB));
        playing.Take(23_760);
        Assert.False(playing.Engine.HasJoined);

        playing.Take(480);

        Assert.True(playing.Engine.HasJoined);
        Assert.Equal(TimeSpan.FromSeconds(0.5), playing.Engine.Position); // the end of the open one, still
        Assert.Equal(TimeSpan.FromSeconds(1), playing.Engine.FollowJoin()!.Duration);
        Assert.Equal(TimeSpan.FromSeconds(0.005), playing.Engine.Position);
        Assert.Null(playing.Engine.FollowJoin());
        await playing.DrainUntilAsync(() => playing.Ends == 1);
        AssertHeard(playing.Heard, 24_000, 48_000);
        Assert.InRange(playing.Joins, 0, 1); // it may be followed before it is reported
    }

    [Fact]
    public async Task The_volume_holds_across_the_join()
    {
        using var playing = new Playing(Level("a.wav", 24_000, LevelA));
        playing.Engine.SetVolume(0.5);
        playing.Take(12_000); // past the glide
        await playing.PrepareAsync(Level("b.wav", 24_000, LevelB));

        await playing.DrainUntilAsync(() => playing.Joins == 1);

        Assert.All(playing.Heard.Skip(480), sample => Assert.True(sample is LevelA / 65536f or LevelB / 65536f));
        Assert.Contains(LevelB / 65536f, playing.Heard);
    }

    [Fact]
    public async Task A_held_file_does_not_start_and_the_open_one_ends()
    {
        using var playing = new Playing(Level("a.wav", 24_000, LevelA));
        await playing.PrepareAsync(Level("b.wav", 24_000, LevelB));
        playing.Take(12_000);

        Assert.True(playing.Engine.HoldJoin());

        await playing.DrainUntilAsync(() => playing.Ends == 1);
        AssertHeard(playing.Heard, 24_000, 0);
        Assert.True(playing.Engine.HasEnded);

        playing.Engine.JoinPrepared(); // after all: at once, and the end is none any more
        Assert.False(playing.Engine.HasEnded);
        await playing.DrainUntilAsync(() => playing.Joins == 1);
        playing.Engine.FollowJoin();
        await playing.DrainUntilAsync(() => playing.Ends == 2);
        AssertHeard(playing.Heard, 24_000, 24_000);
    }

    [Fact]
    public async Task Holding_a_file_that_has_started_comes_too_late()
    {
        using var playing = new Playing(Level("a.wav", 24_000, LevelA));
        await playing.PrepareAsync(Level("b.wav", 24_000, LevelB));
        playing.Take(24_001);

        Assert.False(playing.Engine.HoldJoin());
        playing.Engine.DropPrepared(); // nor can it be dropped

        Assert.Equal("b.wav", Path.GetFileName(playing.Engine.FollowJoin()!.Path));
        await playing.DrainUntilAsync(() => playing.Ends == 1);
        AssertHeard(playing.Heard, 24_000, 24_000);
    }

    [Fact]
    public async Task A_dropped_file_is_closed_and_another_can_follow_instead()
    {
        using var playing = new Playing(Level("a.wav", 48_000, LevelA));
        var dropped = Level("dropped.wav", 24_000, 1);
        await playing.PrepareAsync(dropped);

        playing.Engine.DropPrepared();

        new FileStream(dropped, FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose();
        await playing.PrepareAsync(dropped);
        await playing.PrepareAsync(Level("b.wav", 24_000, LevelB)); // in its place
        await playing.DrainUntilAsync(() => playing.Joins == 1);
        playing.Engine.FollowJoin();
        await playing.DrainUntilAsync(() => playing.Ends == 1);
        AssertHeard(playing.Heard, 48_000, 24_000);
    }

    [Fact]
    public async Task A_seek_near_the_end_holds_the_next_file_which_then_follows_the_new_place()
    {
        using var playing = new Playing(Level("a.wav", 48_000, LevelA));
        await playing.PrepareAsync(Level("b.wav", 24_000, LevelB));
        playing.Take(47_900);

        playing.Engine.Seek(TimeSpan.FromSeconds(0.5));
        playing.Engine.JoinPrepared();

        await playing.DrainUntilAsync(() => playing.Joins == 1);
        playing.Engine.FollowJoin();
        await playing.DrainUntilAsync(() => playing.Ends == 1);
        AssertHeard(playing.Heard, 47_900 + 24_000, 24_000);
    }

    [Fact]
    public async Task A_file_to_follow_that_cannot_open_leaves_the_open_one_as_it_is()
    {
        using var playing = new Playing(Level("a.wav", 24_000, LevelA));

        Assert.Equal(AudioError.UnreadableFile, (await playing.Engine.PrepareNextAsync(Path.Combine(_folder, "missing.wav"))).Error);

        Assert.Throws<InvalidOperationException>(() => playing.Engine.JoinPrepared());
        await playing.DrainUntilAsync(() => playing.Ends == 1);
        AssertHeard(playing.Heard, 24_000, 0);
    }

    [Fact]
    public async Task A_file_that_breaks_while_it_is_prepared_fails_once_it_is_the_open_one()
    {
        using var playing = new Playing(Level("a.wav", 24_000, LevelA), capture => new BreaksInTheNext(capture));
        using var failed = new ManualResetEventSlim();
        playing.Engine.Failed += (_, _) => failed.Set();
        await playing.PrepareAsync(Level("b.wav", 24_000, LevelB));
        playing.Take(23_000);
        Assert.False(failed.Wait(200, TestContext.Current.CancellationToken)); // it has broken by now, but it is not what plays
        playing.Take(2_000);
        Assert.False(failed.IsSet);

        playing.Engine.FollowJoin();
        Assert.False(failed.Wait(100, TestContext.Current.CancellationToken)); // what came before that still plays

        playing.Take(3_800); // it had given 100 ms, of which 1000 frames are heard
        Assert.True(failed.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.Equal(0, playing.Ends);
        Assert.Equal((24_000 + 4_800) * 2, playing.Heard.Count);
    }

    [Fact]
    public async Task A_switch_to_another_file_drops_the_one_that_was_to_follow()
    {
        using var playing = new Playing(Level("a.wav", 48_000, LevelA));
        await playing.PrepareAsync(Level("dropped.wav", 24_000, 1));
        playing.Take(4800);

        Assert.Equal(AudioError.None, playing.Engine.Prepare(Level("b.wav", 24_000, LevelB)).Error);
        playing.Engine.SwitchToPrepared();

        await playing.DrainUntilAsync(() => playing.Ends == 1);
        AssertHeard(playing.Heard, 4800, 24_000);
        Assert.Equal(0, playing.Joins);
    }

    [Fact]
    public async Task The_exact_length_of_a_raw_stream_comes_with_the_join()
    {
        using var playing = new Playing(Level("a.wav", 24_000, LevelA));
        var lengths = 0;
        playing.Engine.DurationChanged += (_, _) => Interlocked.Increment(ref lengths);
        var raw = FormatMedia.Create(_folder, ".aac")!;
        await playing.PrepareAsync(raw.Path);
        playing.Take(24_001);

        var joined = playing.Engine.FollowJoin()!;

        // Counted before the join or after it: whoever listens gets it once.
        if (joined.DurationEstimated) Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref lengths) == 1, TimeSpan.FromSeconds(10)));
        else Assert.InRange(joined.Duration, raw.Reference - TimeSpan.FromMilliseconds(50), raw.Reference + TimeSpan.FromMilliseconds(50));
        Assert.Equal(joined.DurationEstimated ? 1 : 0, lengths);
    }

    [Fact]
    public async Task Files_join_on_a_device_that_runs_in_real_time_without_an_underrun()
    {
        string[] paths = [.. Enumerable.Range(0, 5).Select(i => TestMedia.WriteToneWav(_folder, $"{i}.wav", i % 2 == 0 ? 48000 : 44100, 24_000))];
        using var output = new NullAudioOutput();
        var ended = new EndedFiles();
        using var engine = new AudioEngine(output, ended);
        ended.Listen(engine);
        using var joined = new SemaphoreSlim(0);
        engine.Joined += (_, _) => joined.Release();
        Assert.Equal(AudioError.None, engine.Open(paths[0]).Error);
        Assert.Equal(AudioError.None, engine.Play());

        foreach (var path in paths[1..])
        {
            Assert.Equal(AudioError.None, (await engine.PrepareNextAsync(path)).Error);
            engine.JoinPrepared();
            Assert.True(await joined.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            Assert.Equal(path, engine.FollowJoin()!.Path);
        }

        Assert.True(
            SpinWait.SpinUntil(() => ended.Paths.Contains(paths[^1]), TimeSpan.FromSeconds(10)),
            $"ended: [{string.Join(", ", ended.Paths.Select(Path.GetFileName))}]; the last file is at {engine.Position}, has ended: {engine.HasEnded}, overlaps: {output.IsOverlapping}, the output has failed: {output.HasFailed}");
        Assert.Equal(ended.Paths.Distinct(), ended.Paths); // none more than once
        Assert.Equal(0, output.UnderrunFrames);
    }
}
