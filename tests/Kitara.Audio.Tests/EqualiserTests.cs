using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Audio.Tests;

/// <summary>The equaliser, measured on what the capture output plays: the same native code that a device's callback runs.</summary>
public sealed class EqualiserTests : IDisposable
{
    private const int Rate = 48000;

    /// <summary>How long a change may take to be reached: 5 ms.</summary>
    private const int RampFrames = Rate / 200;

    private static readonly EqualiserCurve Bass = new(0, 12, 12, 6, 0, 0, 0, 0, 0, 0, 0);
    private static readonly EqualiserCurve Mixed = new(0, 5.9, 4.8, 1.5, -1.8, -4.6, -1.1, 2.6, 5.5, 6.6, 7);
    private static readonly EqualiserCurve MixedFifteen = new(-3, 6, -3, 4, 0, -5, 2, 7, -1, 3, -6, 5, 1, -4, 8, -2);

    private readonly string _folder = TestMedia.TempFolder();
    private readonly CaptureAudioOutput _capture = new();

    public void Dispose()
    {
        _capture.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    // ------------------------------------------------------------------ signals and measuring

    private static float[] Tone(double frequency, int frames, double amplitude, int rate = Rate, int channels = 2)
    {
        var samples = new float[frames * channels];
        for (var i = 0; i < samples.Length; i++) samples[i] = (float)(amplitude * Math.Sin(2 * Math.PI * frequency * (i / channels) / rate));
        return samples;
    }

    private static float[] Noise(int samples, double amplitude, int seed = 1)
    {
        var random = new Random(seed);
        return [.. Enumerable.Range(0, samples).Select(_ => (float)(amplitude * ((2 * random.NextDouble()) - 1)))];
    }

    private void Open(int rate = Rate, int channels = 2) => Assert.True(_capture.Open(new AudioFormat(rate, channels)).Succeeded);

    /// <summary>What comes out for these samples, which fit in the deck: a stream of its own.</summary>
    private float[] Play(float[] samples, int channels = 2)
    {
        Assert.Equal(samples.Length / channels, _capture.Flush(samples, deck: 0));
        _capture.Start();
        return Drain(samples.Length);
    }

    /// <summary>The next samples, which are in the decks already.</summary>
    private float[] Drain(int samples)
    {
        var heard = new float[samples];
        Assert.Equal(samples / _capture.Format.Channels, _capture.Drain(heard));
        return heard;
    }

    /// <summary>The level in dB of a tone in the left channel, over the second half, when the filters have settled.</summary>
    private static double Level(float[] heard, double frequency, double amplitude, int rate = Rate)
    {
        // Least squares for a·sin + b·cos: exact for a pure tone, whatever its frequency.
        double ss = 0, cc = 0, sc = 0, xs = 0, xc = 0;
        for (var i = heard.Length / 4; i < heard.Length / 2; i++)
        {
            var (sin, cos) = Math.SinCos(2 * Math.PI * frequency * i / rate);
            ss += sin * sin;
            cc += cos * cos;
            sc += sin * cos;
            xs += heard[i * 2] * sin;
            xc += heard[i * 2] * cos;
        }

        var determinant = (ss * cc) - (sc * sc);
        var (a, b) = (((xs * cc) - (xc * sc)) / determinant, ((xc * ss) - (xs * sc)) / determinant);
        return 20 * Math.Log10(Math.Sqrt((a * a) + (b * b)) / amplitude);
    }

    private double LevelAt(double frequency, int rate = Rate)
    {
        const double amplitude = 0.05; // far from full scale, whatever the gain
        return Level(Play(Tone(frequency, rate, amplitude, rate)), frequency, amplitude, rate);
    }

    // ------------------------------------------------------------------ the filters

    [Theory]
    [InlineData(10, 12)]
    [InlineData(10, -15)]
    [InlineData(15, 15)]
    [InlineData(15, -12)]
    public void A_band_alone_gives_a_tone_at_its_centre_its_gain(int bands, double gain)
    {
        Open();
        for (var band = 0; band < bands; band++)
        {
            var gains = new double[bands];
            gains[band] = gain;
            var curve = new EqualiserCurve(0, gains);
            _capture.SetEqualiser(curve, deck: 0);

            Assert.Equal(gain, LevelAt(curve.Centres[band]), 0.001);
        }
    }

    [Fact]
    public void Half_a_band_away_from_the_centre_half_the_gain_is_left()
    {
        Open();
        _capture.SetEqualiser(new EqualiserCurve(0, 0, 0, 0, 0, 0, 12, 0, 0, 0, 0), deck: 0);

        Assert.Equal(6, LevelAt(1000 / Math.Sqrt(2)), 0.05);
        Assert.Equal(6, LevelAt(1000 * Math.Sqrt(2)), 0.05);
    }

    /// <summary>
    /// Levels at the centres, where neighbouring bands add up. The expected ones are not from Kitara's code: they were
    /// worked out apart from it, from the analogue filter (s² + s·A/Q + 1) / (s² + s/(A·Q) + 1) at the warped frequencies.
    /// </summary>
    public static TheoryData<EqualiserCurve, double[]> Responses => new()
    {
        { Mixed, [6.8234, 6.0879, 2.1202, -2.1580, -4.8566, -1.1927, 3.7485, 7.9300, 9.9587, 7.7557] },
        { MixedFifteen, [2.4651, -3.4379, 0.4083, -3.0184, -6.7266, -0.3847, 4.0512, -1.6170, -0.9714, -6.7296, 0.8639, -1.4907, -4.3161, 3.2890, -3.9751] },
    };

    [Theory]
    [MemberData(nameof(Responses), DisableDiscoveryEnumeration = true)]
    public void The_bands_of_a_curve_and_its_pre_amplifier_add_up(EqualiserCurve curve, double[] expected)
    {
        Open();
        _capture.SetEqualiser(curve, deck: 0);

        for (var band = 0; band < expected.Length; band++) Assert.Equal(expected[band], LevelAt(curve.Centres[band]), 0.001);
    }

    [Theory]
    [InlineData(22050)]
    [InlineData(32000)]
    public void A_band_at_or_above_half_the_sample_rate_is_left_out_and_the_others_act(int rate)
    {
        Open(rate);
        var noise = Noise(rate, 0.1);
        _capture.SetEqualiser(new EqualiserCurve(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 15), deck: 0);
        Assert.Equal(noise, Play(noise));

        _capture.SetEqualiser(new EqualiserCurve(0, 0, 0, 0, 0, 0, 0, 0, 0, 12, 15), deck: 0);
        Assert.Equal(12, LevelAt(8000, rate), 0.001);
    }

    [Fact]
    public void From_nine_tenths_of_half_the_sample_rate_up_a_band_is_left_out_and_just_below_that_it_acts()
    {
        Open(24000); // the limit is 10.8 kHz
        var noise = Noise(24000, 0.1);
        _capture.SetEqualiser(new EqualiserCurve(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 15, 0), deck: 0); // 11,468 Hz
        Assert.Equal(noise, Play(noise));

        _capture.Close();
        Open(40000); // 18 kHz
        _capture.SetEqualiser(new EqualiserCurve(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 12), deck: 0);
        Assert.Equal(12, LevelAt(16000, 40000), 0.001);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(6)]
    [InlineData(8)]
    public void Each_channel_is_filtered_by_itself(int channels)
    {
        const int Frames = 4800;
        var tracks = Enumerable.Range(0, channels).Select(c => Noise(Frames, 0.1, seed: c)).ToArray();
        float[] Interleaved(int count, Func<int, float[]> track) => [.. Enumerable.Range(0, Frames * count).Select(i => track(i % count)[i / count])];
        _capture.SetEqualiser(MixedFifteen, deck: 0);

        Open(channels: channels);
        var heard = Play(Interleaved(channels, c => tracks[c]), channels);

        Open();
        for (var c = 0; c < channels; c++)
        {
            var alone = Play(Interleaved(2, _ => tracks[c]));
            Assert.Equal(alone.Where((_, i) => i % 2 == 0), heard.Where((_, i) => i % channels == c));
        }
    }

    // ------------------------------------------------------------------ unchanged

    [Fact]
    public void Off_or_flat_leaves_every_sample_as_it_is_also_one_above_full_scale()
    {
        Open();
        var noise = Noise(2 * Rate, 1.5);

        Assert.Equal(noise, Play(noise));
        _capture.SetEqualiser(EqualiserCurve.Flat, deck: 0);
        Assert.Equal(noise, Play(noise));
        _capture.SetEqualiser(new EqualiserCurve(0, new double[15]), deck: 0);
        Assert.Equal(noise, Play(noise));
        _capture.SetEqualiser(null, deck: 0);
        Assert.Equal(noise, Play(noise));
    }

    [Theory]
    [InlineData(0)] // off
    [InlineData(10)]
    [InlineData(15)]
    public void Turned_off_or_flat_while_it_plays_the_samples_are_unchanged_5_ms_later(int bands)
    {
        Open();
        var noise = Noise(2 * Rate, 0.1);
        _capture.SetEqualiser(MixedFifteen, deck: 0);
        Assert.Equal(Rate, _capture.Flush(noise, deck: 0));
        _capture.Start();
        Assert.NotEqual(noise[..2000], Drain(2000));

        _capture.SetEqualiser(bands == 0 ? null : new EqualiserCurve(0, new double[bands]), deck: 0);

        Assert.NotEqual(noise[2000..(2000 + RampFrames)], Drain(RampFrames)); // half of it
        Drain(RampFrames);
        Assert.Equal(noise[(2000 + (2 * RampFrames))..(2 * Rate)], Drain((2 * Rate) - 2000 - (2 * RampFrames)));
    }

    // ------------------------------------------------------------------ changes

    [Fact]
    public void A_change_acts_on_what_is_already_buffered_and_glides_there_within_5_ms()
    {
        Open();
        var level = new float[2 * Rate];
        Array.Fill(level, 0.5f);
        Assert.Equal(Rate, _capture.Write(level, deck: 0));
        _capture.Start();
        Drain(200);

        _capture.SetEqualiser(new EqualiserCurve(-6, new double[10]), deck: 0);

        var glide = Drain(RampFrames * 2);
        const double End = 0.25059361681; // 0.5 less 6 dB
        for (var i = 0; i < RampFrames; i++)
        {
            Assert.InRange((i == 0 ? 0.5f : glide[(i - 1) * 2]) - glide[i * 2], 0, 0.25 / RampFrames * 1.01);
            Assert.Equal(glide[i * 2], glide[(i * 2) + 1]);
        }

        Assert.All(Drain(2000), sample => Assert.Equal(End, sample, 1e-6));
    }

    /// <summary>The largest step between neighbouring samples of the left channel.</summary>
    private static double LargestStep(IReadOnlyList<float> heard)
    {
        var largest = 0.0;
        for (var i = 2; i < heard.Count; i += 2) largest = Math.Max(largest, Math.Abs(heard[i] - heard[i - 2]));
        return largest;
    }

    [Fact]
    public void Curves_that_change_as_fast_as_they_can_never_click()
    {
        Open();
        const double Frequency = 100, Amplitude = 0.1;
        var steepest = 2 * Math.PI * Frequency / Rate * Amplitude; // of the tone itself
        EqualiserCurve?[] curves = [Mixed, null, Bass, MixedFifteen, EqualiserCurve.Flat, new EqualiserCurve(6, new double[10]), MixedFifteen, null];
        Assert.Equal(Rate, _capture.Flush(Tone(Frequency, Rate, Amplitude), deck: 0));
        _capture.Start();
        var heard = new List<float>();
        var random = new Random(3);
        for (var frames = 0; frames < Rate;)
        {
            // Also in the middle of a glide.
            var n = Math.Min(random.Next(1, 700), Rate - frames);
            heard.AddRange(Drain(2 * n));
            frames += n;
            _capture.SetEqualiser(curves[random.Next(curves.Length)], deck: 0);
        }

        // Twelve decibels are 4 times as steep; the glide adds a little. A hard change jumps by up to 0.3.
        Assert.InRange(LargestStep(heard), 0, 5 * steepest);
    }

    [Fact]
    public void A_curve_set_while_stopped_holds_from_the_first_frame_and_outlives_close_and_open()
    {
        var noise = Noise(Rate, 0.1);
        Open();
        _capture.SetEqualiser(Mixed, deck: 0);
        var expected = Play(noise);

        _capture.Close();
        Open(44100);
        Assert.NotEqual(expected, Play(noise));
        _capture.Close();
        Open();

        Assert.Equal(expected, Play(noise));
    }

    // ------------------------------------------------------------------ level

    [Fact]
    public void What_it_lifts_above_full_scale_is_cut_off_there_after_the_volume()
    {
        Open();
        var tone = Tone(1000, Rate, 0.9);
        _capture.SetEqualiser(new EqualiserCurve(12, new double[10]), deck: 0);

        var loud = Play(tone);
        Assert.Equal(1f, loud.Max());
        Assert.Equal(-1f, loud.Min());
        var louder = tone.Select(s => (float)(s * Math.Pow(10, 12 / 20.0))).ToArray();
        Assert.All(Enumerable.Range(0, tone.Length).Where(i => Math.Abs(louder[i]) < 1), i => Assert.Equal(louder[i], loud[i], 1e-6f));

        _capture.Stop();
        _capture.SetVolume(0.2); // leaves 0.72 of it: nothing is cut off
        Assert.Equal(0.9 * Math.Pow(10, 12 / 20.0) * 0.2, Play(tone).Max(), 1e-4);
    }

    // ------------------------------------------------------------------ two decks

    /// <summary>Two decks heard together for 0.4 s, each with a tone on one side only.</summary>
    private float[] PlayOverlap(EqualiserCurve? left, EqualiserCurve? right)
    {
        const int Frames = Rate / 2;
        using var capture = new CaptureAudioOutput();
        Assert.True(capture.Open(new AudioFormat(Rate, 2)).Succeeded);
        capture.SetEqualiser(left, deck: 0);
        capture.SetEqualiser(right, deck: 1);
        for (var deck = 0; deck < 2; deck++)
        {
            var tone = Tone(100 * (deck + 1), Frames, 0.2);
            for (var i = 1 - deck; i < tone.Length; i += 2) tone[i] = 0;
            Assert.Equal(Frames, capture.Flush(tone, deck));
            capture.MarkEndOfStream(deck);
        }

        capture.SetOverlappingJoin(Rate / 10, 4 * Rate / 10, Rate / 10);
        capture.Start();
        var heard = new float[2 * 6 * Rate / 10];
        Assert.Equal(heard.Length / 2, capture.Drain(heard));
        return heard;
    }

    [Fact]
    public void Each_deck_of_an_overlap_has_its_own_curve_and_a_flat_one_is_unchanged()
    {
        static IEnumerable<float> Side(float[] heard, int side) => heard.Where((_, i) => i % 2 == side);
        var plain = PlayOverlap(null, null);

        var second = PlayOverlap(EqualiserCurve.Flat, Bass);
        Assert.Equal(Side(plain, 0), Side(second, 0));
        Assert.NotEqual(Side(plain, 1), Side(second, 1));

        var first = PlayOverlap(Bass, null);
        Assert.Equal(Side(plain, 1), Side(first, 1));
        Assert.NotEqual(Side(plain, 0), Side(first, 0));
    }

    [Fact]
    public void A_join_between_two_curves_glides_from_one_to_the_other()
    {
        Open();
        const double Frequency = 60, Amplitude = 0.1;
        var tone = Tone(Frequency, Rate, Amplitude);
        _capture.SetEqualiser(Bass, deck: 0);
        _capture.Flush(tone.AsSpan(0, Rate), deck: 0);
        _capture.Flush(tone.AsSpan(Rate), deck: 1);
        _capture.MarkEndOfStream(0);
        _capture.MarkEndOfStream(1);
        _capture.SetJoin(true);
        _capture.Start();

        var heard = Drain(2 * Rate);

        // Twelve decibels and a neighbour's share are 5 times as steep.
        Assert.InRange(LargestStep(heard), 0, 7 * (2 * Math.PI * Frequency / Rate * Amplitude));
        Assert.Equal(tone[(Rate + (2 * RampFrames))..], heard[(Rate + (2 * RampFrames))..]);
    }

    // ------------------------------------------------------------------ files

    private static AudioEngine StartEngine(IAudioOutput output) => new(output, NullLogger<AudioEngine>.Instance);

    /// <summary>A low tone, which rings long, and a high one; whole or a part of it.</summary>
    private string WriteChord(string name, int first, int frames) => TestMedia.WriteWav(_folder, name, Rate, frames, i =>
    {
        var t = (double)(first + i) / Rate;
        var sample = (short)Math.Round(3000 * (Math.Sin(2 * Math.PI * 47 * t) + Math.Sin(2 * Math.PI * 5000 * t)));
        return (sample, (short)-sample);
    });

    [Fact]
    public async Task A_file_cut_in_two_plays_as_if_it_were_one_also_with_a_curve_chosen_when_the_second_half_waits()
    {
        const int Cut = 30_011, Whole = 70_000, Changed = 20_000;
        float[] unbroken;
        using (var capture = new CaptureAudioOutput())
        using (var engine = StartEngine(capture))
        {
            var equaliser = new FileEqualiser { Curve = Mixed };
            Assert.Equal(AudioError.None, engine.Open(WriteChord("whole.wav", 0, Whole), equaliser).Error);
            Assert.Equal(AudioError.None, engine.Play());
            var before = AudioEngineTests.Take(capture, Changed);
            equaliser.Curve = MixedFifteen;
            engine.UpdateEqualiser();
            unbroken = [.. before, .. AudioEngineTests.Take(capture, Whole - Changed)];
        }

        using var joined = StartEngine(_capture);
        var shared = new FileEqualiser { Curve = Mixed };
        Assert.Equal(AudioError.None, joined.Open(WriteChord("1.wav", 0, Cut), shared).Error);
        Assert.Equal(AudioError.None, (await joined.PrepareNextAsync(WriteChord("2.wav", Cut, Whole - Cut), shared)).Error);
        joined.JoinPrepared();
        Assert.Equal(AudioError.None, joined.Play());
        var heard = AudioEngineTests.Take(_capture, Changed);
        shared.Curve = MixedFifteen;
        joined.UpdateEqualiser();
        heard = [.. heard, .. AudioEngineTests.Take(_capture, Whole - Changed)];

        Assert.Equal(unbroken, heard);
    }

    /// <summary>One second of a chord, then silence.</summary>
    private string WriteChordAndSilence(string name) => TestMedia.WriteWav(_folder, name, Rate, 3 * Rate, i =>
        i < Rate ? ((short)(6000 * Math.Sin(2 * Math.PI * 40 * i / Rate)), (short)6000) : ((short)0, (short)0));

    [Fact]
    public void Nothing_of_what_was_heard_rings_on_after_a_seek_or_in_another_file()
    {
        using var engine = StartEngine(_capture);
        var bass = new FileEqualiser { Curve = Bass };
        Assert.Equal(AudioError.None, engine.Open(WriteChordAndSilence("1.wav"), bass).Error);
        Assert.Equal(AudioError.None, engine.Play());
        AudioEngineTests.Take(_capture, 10_000);

        engine.Seek(TimeSpan.FromSeconds(2));
        Assert.All(AudioEngineTests.Take(_capture, 4800), sample => Assert.Equal(0f, sample));

        engine.Seek(TimeSpan.Zero);
        AudioEngineTests.Take(_capture, 10_000);
        Assert.Equal(AudioError.None, engine.Prepare(TestMedia.WriteWav(_folder, "silence.wav", Rate, Rate, _ => (0, 0)), bass).Error);
        engine.SwitchToPrepared();
        Assert.All(AudioEngineTests.Take(_capture, 4800), sample => Assert.Equal(0f, sample));
    }

    // A curve that is only a gain: a constant level then tells at every sample which one acts.
    private static readonly EqualiserCurve Half = new(20 * Math.Log10(0.5), new double[10]);
    private static readonly EqualiserCurve Quarter = new(20 * Math.Log10(0.25), new double[15]);

    private const float Plain = 0.5f;

    /// <summary>A constant level on the left, on the right, or on both sides.</summary>
    private string WriteLevel(string name, int frames, bool left = true, bool right = true) =>
        TestMedia.WriteWav(_folder, name, Rate, frames, _ => (left ? (short)16384 : (short)0, right ? (short)16384 : (short)0));

    private static void AssertLevel(float expected, IEnumerable<float> heard) => Assert.All(heard, sample => Assert.Equal(expected, sample, 1e-5f));

    [Fact]
    public async Task At_a_join_each_file_has_its_own_curve_up_to_its_last_and_from_its_first_frame()
    {
        const int First = 20_011;
        using var engine = StartEngine(_capture);
        Assert.Equal(AudioError.None, engine.Open(WriteLevel("1.wav", First), new FileEqualiser { Curve = Half }).Error);
        Assert.Equal(AudioError.None, (await engine.PrepareNextAsync(WriteLevel("2.wav", Rate), new FileEqualiser { Curve = null })).Error);
        engine.JoinPrepared();
        Assert.Equal(AudioError.None, engine.Play());

        AssertLevel(Plain / 2, AudioEngineTests.Take(_capture, First));
        var glide = AudioEngineTests.Take(_capture, RampFrames);
        for (var i = 0; i < RampFrames; i++) Assert.Equal((Plain / 2) + (Plain / 2 * (i + 1) / RampFrames), glide[2 * i], 1e-5f);
        AssertLevel(Plain, AudioEngineTests.Take(_capture, 4800));
    }

    [Fact]
    public async Task In_a_crossfade_each_file_keeps_its_own_curve_also_when_one_of_them_changes()
    {
        using var engine = StartEngine(_capture);
        var (old, next) = (new FileEqualiser { Curve = Half }, new FileEqualiser { Curve = Quarter });
        Assert.Equal(AudioError.None, engine.Open(WriteLevel("1.wav", Rate, right: false), old).Error);
        Assert.Equal(AudioError.None, (await engine.PrepareNextAsync(WriteLevel("2.wav", 2 * Rate, left: false), next)).Error);
        engine.JoinPrepared(new Crossfade(TimeSpan.FromSeconds(0.5), TimeSpan.Zero));
        Assert.Equal(AudioError.None, engine.Play());
        AudioEngineTests.Take(_capture, Rate / 2);

        // By the shape of a crossfade the two gains, here with a fade-in that is over, are divided by their sum.
        void AssertGains(int from, float left, float right)
        {
            var heard = AudioEngineTests.Take(_capture, 2400);
            for (var i = 0; i < 2400; i++)
            {
                var falling = 1 - ((from + i + 1) / (Rate / 2f));
                Assert.Equal(Plain * left * falling / (falling + 1), heard[2 * i], 1e-4f);
                Assert.Equal(Plain * right / (falling + 1), heard[(2 * i) + 1], 1e-4f);
            }
        }

        AudioEngineTests.Take(_capture, RampFrames);
        AssertGains(RampFrames, 0.5f, 0.25f);
        engine.FollowJoin();
        AssertGains(RampFrames + 2400, 0.5f, 0.25f);

        old.Curve = null;
        engine.UpdateEqualiser();
        AudioEngineTests.Take(_capture, RampFrames);
        AssertGains((2 * RampFrames) + 4800, 1, 0.25f);
        next.Curve = Half;
        engine.UpdateEqualiser();
        AudioEngineTests.Take(_capture, RampFrames);
        AssertGains((3 * RampFrames) + 7200, 1, 0.5f);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // chosen when it waits in its deck already
    public void A_file_that_takes_over_has_its_own_curve_from_its_first_frame(bool isLate)
    {
        using var engine = StartEngine(_capture);
        Assert.Equal(AudioError.None, engine.Open(WriteLevel("1.wav", Rate), new FileEqualiser { Curve = Half }).Error);
        Assert.Equal(AudioError.None, engine.Play());
        var next = new FileEqualiser { Curve = isLate ? null : Quarter };
        Assert.Equal(AudioError.None, engine.Prepare(WriteLevel("2.wav", Rate), next).Error);
        AssertLevel(Plain / 2, AudioEngineTests.Take(_capture, 4800));
        next.Curve = Quarter;
        if (isLate) engine.UpdateEqualiser();

        engine.SwitchToPrepared();

        AssertLevel(Plain / 4, AudioEngineTests.Take(_capture, 4800));
        Assert.Equal(AudioError.None, engine.Open(WriteLevel("3.wav", Rate)).Error); // without an equaliser
        Assert.Equal(AudioError.None, engine.Play());
        AssertLevel(Plain, AudioEngineTests.Take(_capture, 4800));
    }

    [Fact]
    public void A_pause_changes_nothing_in_what_is_heard()
    {
        var path = WriteChord("chord.wav", 0, Rate);
        float[] PlayWith(bool pause)
        {
            using var capture = new CaptureAudioOutput();
            using var engine = StartEngine(capture);
            Assert.Equal(AudioError.None, engine.Open(path, new FileEqualiser { Curve = Bass }).Error);
            Assert.Equal(AudioError.None, engine.Play());
            var before = AudioEngineTests.Take(capture, 10_000);
            if (pause)
            {
                Assert.Equal(AudioError.None, engine.Pause());
                Assert.Equal(AudioError.None, engine.Play());
            }

            return [.. before, .. AudioEngineTests.Take(capture, 10_000)];
        }

        Assert.Equal(PlayWith(pause: false), PlayWith(pause: true));
    }

    [Fact]
    public void A_curve_has_10_or_15_bands_of_at_most_15_dB()
    {
        Assert.Throws<ArgumentException>(() => new EqualiserCurve(0, new double[12]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new EqualiserCurve(15.1, new double[10]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new EqualiserCurve(0, 0, 0, 0, 0, -16, 0, 0, 0, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new EqualiserCurve(double.NaN, new double[10]));
        Assert.Equal(16000, EqualiserCurve.Flat.Centres[^1]);
        Assert.Equal(15, new EqualiserCurve(0, new double[15]).Centres.Count);
    }
}
