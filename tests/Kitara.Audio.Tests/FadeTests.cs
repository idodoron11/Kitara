namespace Kitara.Audio.Tests;

/// <summary>The fade on everything the output plays, over capture output: the same native code that a device's callback runs.</summary>
public sealed class FadeTests : IDisposable
{
    private const int Rate = 48000;

    /// <summary>The longest that an immediate cut may take: 5 ms.</summary>
    private const int RampFrames = Rate / 200;

    private const int HalfSecond = Rate / 2;

    private static readonly TimeSpan Smooth = TimeSpan.FromMilliseconds(500);

    private readonly CaptureAudioOutput _capture = new();

    public void Dispose() => _capture.Dispose();

    /// <summary>Starts the output with a full ring of full-scale samples, so what comes out is the gain itself.</summary>
    private void StartWithFullScale()
    {
        Assert.True(_capture.Open(new AudioFormat(Rate, 2)).Succeeded);
        Refill();
        _capture.Start();
    }

    private void Refill()
    {
        var ones = new float[Rate * 2];
        Array.Fill(ones, 1f);
        _capture.Write(ones, deck: 0);
    }

    /// <summary>The gain on each of the next frames, at most <paramref name="frames"/>, read a device's 10 ms at a time; it ends where the output holds.</summary>
    private float[] Gains(int frames)
    {
        var gains = new List<float>();
        var period = new float[480 * 2];
        while (gains.Count < frames)
        {
            var got = _capture.Drain(period.AsSpan(0, Math.Min(480, frames - gains.Count) * 2));
            if (got == 0) break;
            for (var i = 0; i < got; i++)
            {
                Assert.Equal(period[i * 2], period[(i * 2) + 1]);
                gains.Add(period[i * 2]);
            }
        }

        return [.. gains];
    }

    /// <summary>No step between neighbours that is bigger than a full ramp of 5 ms makes, from the gain before them on.</summary>
    private static void AssertNoJump(float before, float[] gains)
    {
        foreach (var gain in gains)
        {
            Assert.InRange(gain, before - (1.01f / RampFrames), before + (1.01f / RampFrames));
            before = gain;
        }
    }

    private static void AssertNeverRises(float before, float[] gains)
    {
        foreach (var gain in gains)
        {
            Assert.True(gain <= before, $"rose from {before} to {gain}");
            before = gain;
        }
    }

    [Theory]
    [InlineData(500)]
    [InlineData(80)]
    public void A_fade_out_follows_its_curve_and_then_holds_what_is_left(int milliseconds)
    {
        StartWithFullScale();
        Gains(1000);

        _capture.FadeOut(TimeSpan.FromMilliseconds(milliseconds));

        Assert.False(_capture.IsFadedOut);
        var gains = Gains(Rate);
        var length = Rate * milliseconds / 1000;
        Assert.Equal(length, gains.Length);
        FadeCurve.AssertFollowed(gains);
        Assert.True(_capture.IsFadedOut);
        Assert.Equal(1000 + length, _capture.FramesConsumed);
    }

    [Fact]
    public void A_fade_out_without_a_length_is_a_straight_ramp_of_5_ms()
    {
        StartWithFullScale();
        Gains(1000);

        _capture.FadeOut(TimeSpan.Zero);

        var gains = Gains(Rate);
        Assert.Equal(RampFrames, gains.Length);
        AssertNoJump(1, gains);
        AssertNeverRises(1, gains);
        Assert.Equal(0f, gains[^1]);
    }

    [Fact]
    public void A_fade_out_ends_after_the_last_frame_of_the_stream_but_waits_for_frames_that_are_only_late()
    {
        StartWithFullScale();
        Gains(Rate - 100);
        _capture.FadeOut(TimeSpan.Zero);
        Assert.Equal(100, Gains(Rate).Length);

        Assert.Equal(0, _capture.Drain(new float[480 * 2]));
        Assert.False(_capture.IsFadedOut);

        _capture.MarkEndOfStream(deck: 0);
        Assert.Equal(0, _capture.Drain(new float[480 * 2]));
        Assert.True(_capture.IsFadedOut);
    }

    [Fact]
    public void A_fade_in_brings_back_what_was_held_from_silence()
    {
        StartWithFullScale();
        _capture.FadeOut(TimeSpan.Zero);
        Gains(Rate);

        _capture.FadeIn(TimeSpan.FromMilliseconds(250));

        Assert.False(_capture.IsFadedOut);
        var gains = Gains(Rate / 2);
        AssertNoJump(0, gains);
        Assert.Equal(gains.Order(), gains);
        Assert.InRange(Array.FindIndex(gains, gain => gain == 1f), Rate * 249 / 1000, Rate * 251 / 1000);
    }

    [Fact]
    public void A_fade_in_without_a_length_plays_from_its_first_sample_unchanged()
    {
        StartWithFullScale();
        _capture.FadeOut(TimeSpan.Zero);
        Gains(Rate);

        _capture.FadeIn(TimeSpan.Zero);

        Assert.All(Gains(1000), gain => Assert.Equal(1f, gain));
    }

    [Fact]
    public void A_stopped_output_fades_in_from_silence()
    {
        StartWithFullScale();
        Gains(1000);
        _capture.Stop();

        _capture.FadeIn(TimeSpan.FromMilliseconds(50));
        _capture.Start();

        var gains = Gains(Rate / 10);
        AssertNoJump(0, gains);
        Assert.InRange(Array.FindIndex(gains, gain => gain == 1f), Rate * 49 / 1000, Rate * 51 / 1000);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(480)]
    [InlineData(5000)]
    [InlineData(HalfSecond - 1)]
    public void A_fade_in_during_a_fade_out_goes_on_from_the_level_reached(int after)
    {
        StartWithFullScale();
        _capture.FadeOut(Smooth);
        var reached = Gains(after)[^1];

        _capture.FadeIn(TimeSpan.FromMilliseconds(250));

        var gains = Gains(Rate / 3);
        AssertNoJump(reached, gains);
        Assert.Equal(gains.Order(), gains);
        Assert.Equal(1f, gains[^1]);
        Assert.False(_capture.IsFadedOut);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(480)]
    [InlineData(11_999)]
    public void A_fade_out_during_a_fade_in_goes_down_from_the_level_reached(int after)
    {
        StartWithFullScale();
        _capture.FadeOut(TimeSpan.Zero);
        Gains(Rate);
        _capture.FadeIn(TimeSpan.FromMilliseconds(250));
        var reached = Gains(after)[^1];

        _capture.FadeOut(Smooth);

        var gains = Gains(Rate / 2);
        AssertNoJump(reached, gains);
        AssertNeverRises(reached, gains);
        Assert.Equal(0f, gains[^1]);
        Assert.True(_capture.IsFadedOut);
    }

    [Fact]
    public void A_second_fade_out_never_makes_the_first_last_longer_and_a_shorter_one_ends_it_sooner()
    {
        StartWithFullScale();
        _capture.FadeOut(Smooth);
        var first = Gains(HalfSecond - 1000);

        _capture.FadeOut(Smooth);
        var second = Gains(500);
        AssertNeverRises(first[^1], second);
        _capture.FadeOut(TimeSpan.FromMilliseconds(80)); // longer than what is left
        var third = Gains(100);
        AssertNeverRises(second[^1], third);
        _capture.FadeOut(TimeSpan.Zero);

        var last = Gains(Rate);
        Assert.Equal(RampFrames, last.Length);
        AssertNoJump(third[^1], last);
        AssertNeverRises(third[^1], last);
        Assert.True(_capture.IsFadedOut);
    }

    [Fact]
    public void A_flush_while_faded_out_plays_its_frames_only_once_faded_in()
    {
        StartWithFullScale();
        _capture.FadeOut(TimeSpan.Zero);
        Gains(Rate);

        _capture.Flush([.. Enumerable.Repeat(0.25f, 100 * 2)], deck: 0);

        Assert.Empty(Gains(100));
        _capture.FadeIn(TimeSpan.Zero);
        Assert.All(Gains(100), gain => Assert.Equal(0.25f, gain));
    }

    [Fact]
    public void The_fade_and_the_volume_multiply()
    {
        StartWithFullScale();
        _capture.SetVolume(0.5);
        Gains(RampFrames);
        _capture.FadeOut(Smooth);
        Assert.Equal(0.25, Gains(HalfSecond / 10)[^1], 0.001); // half the volume, and half the fade at 10 per cent

        _capture.SetVolume(1);

        Assert.Equal(0.1505, Gains(HalfSecond * 4 / 10)[^1], 0.001);
    }

    [Fact]
    public void An_opened_output_is_not_faded()
    {
        StartWithFullScale();
        _capture.FadeOut(TimeSpan.Zero);
        Gains(Rate);
        _capture.Close();

        StartWithFullScale();

        Assert.False(_capture.IsFadedOut);
        Assert.All(Gains(1000), gain => Assert.Equal(1f, gain));
    }

    [Fact]
    public void A_device_holds_at_the_end_of_a_fade_and_its_silence_is_no_underrun()
    {
        using var output = new NullAudioOutput(); // consumes in real time, as a device does
        Assert.True(output.Open(new AudioFormat(0, 2)).Succeeded);
        var rate = output.Format.SampleRate;
        output.Write(new float[rate * 2], deck: 0);
        output.Start();

        output.FadeOut(TimeSpan.FromMilliseconds(50));

        Assert.True(SpinWait.SpinUntil(() => output.IsFadedOut, TimeSpan.FromSeconds(10)));
        var consumed = output.FramesConsumed;
        Thread.Sleep(100); // a device that went on would take more
        Assert.Equal(consumed, output.FramesConsumed);
        Assert.Equal(0, output.UnderrunFrames);
    }

    [Fact]
    public void A_fade_on_a_device_ends_also_when_no_frames_are_left()
    {
        using var output = new NullAudioOutput();
        Assert.True(output.Open(new AudioFormat(0, 2)).Succeeded);
        output.Write(new float[480 * 2], deck: 0);
        output.MarkEndOfStream(deck: 0);
        output.Start();

        output.FadeOut(Smooth);

        Assert.True(SpinWait.SpinUntil(() => output.IsFadedOut, TimeSpan.FromSeconds(10)));
    }
}
