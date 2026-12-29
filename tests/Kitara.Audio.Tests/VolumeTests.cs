using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Audio.Tests;

/// <summary>The volume, over capture output: the same native code that a device's callback runs.</summary>
public sealed class VolumeTests : IDisposable
{
    private const int Rate = 48000;

    /// <summary>How long a change may take to be reached: 5 ms.</summary>
    private const int RampFrames = Rate / 200;

    private readonly string _folder = TestMedia.TempFolder();
    private readonly CaptureAudioOutput _capture = new();

    public void Dispose()
    {
        _capture.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    /// <summary>Opens the output and writes <paramref name="frames"/> frames of full-scale samples, so what comes out is the gain itself.</summary>
    private void OpenWithFullScale(int frames = Rate)
    {
        Assert.True(_capture.Open(new AudioFormat(Rate, 2)).Succeeded);
        var ones = new float[frames * 2];
        Array.Fill(ones, 1f);
        Assert.Equal(frames, _capture.Write(ones, deck: 0));
    }

    /// <summary>The gain on each of the next frames; both channels always have the same.</summary>
    private float[] Gains(int frames)
    {
        var samples = AudioEngineTests.Take(_capture, frames);
        for (var i = 0; i < frames; i++) Assert.Equal(samples[i * 2], samples[(i * 2) + 1]);
        return [.. samples.Where((_, i) => i % 2 == 0)];
    }

    [Fact]
    public void A_change_acts_on_what_is_already_buffered_and_glides_there_within_5_ms()
    {
        OpenWithFullScale();
        _capture.Start();
        Assert.All(Gains(100), gain => Assert.Equal(1f, gain));

        _capture.SetVolume(0.5);

        var gains = Gains(RampFrames * 2);
        var before = 1f;
        foreach (var gain in gains.Take(RampFrames))
        {
            Assert.InRange(before - gain, 0, 0.5 / RampFrames * 1.01);
            before = gain;
        }
        Assert.All(gains.Skip(RampFrames), gain => Assert.Equal(0.5f, gain));
    }

    [Fact]
    public void A_change_during_the_glide_goes_on_from_the_level_it_has_reached()
    {
        OpenWithFullScale();
        _capture.Start();
        _capture.SetVolume(0);
        var reached = Gains(RampFrames / 2)[^1];
        Assert.InRange(reached, 0.45, 0.55);

        _capture.SetVolume(1);

        var gains = Gains(RampFrames * 2);
        Assert.InRange(gains[0] - reached, 0, 1.01 / RampFrames);
        Assert.Equal(gains.Order(), gains);
        Assert.All(gains.Skip(RampFrames), gain => Assert.Equal(1f, gain));
    }

    [Fact]
    public void Zero_is_silent()
    {
        OpenWithFullScale();
        _capture.Start();
        _capture.SetVolume(0);
        Gains(RampFrames);
        Assert.All(Gains(1000), gain => Assert.Equal(0f, gain));
    }

    [Fact]
    public void A_change_while_stopped_holds_from_the_first_frame_that_plays()
    {
        OpenWithFullScale();
        _capture.Start();
        Gains(100);
        _capture.Stop();

        _capture.SetVolume(0);

        _capture.Start();
        Assert.All(Gains(1000), gain => Assert.Equal(0f, gain));
    }

    [Theory]
    [InlineData(2.0, 1f)]
    [InlineData(-1.0, 0f)]
    [InlineData(double.NaN, 0f)]
    public void A_gain_out_of_range_is_brought_into_it(double gain, float expected)
    {
        OpenWithFullScale();
        _capture.SetVolume(gain);
        _capture.Start();
        Assert.All(Gains(100), actual => Assert.Equal(expected, actual));
    }

    [Fact]
    public void At_full_volume_a_file_plays_with_its_samples_unchanged()
    {
        var path = TestMedia.WriteToneWav(_folder, "tone.wav", Rate, Rate);
        using var engine = new AudioEngine(_capture, NullLogger<AudioEngine>.Instance);
        Assert.Equal(AudioError.None, engine.Open(path).Error);
        engine.SetVolume(0.3);
        engine.SetVolume(1);

        var played = AudioEngineTests.PlayToEnd(engine, _capture);

        // The file is 16-bit PCM behind a 44-byte header.
        var stored = File.ReadAllBytes(path).AsSpan(44);
        var expected = new float[stored.Length / 2];
        for (var i = 0; i < expected.Length; i++) expected[i] = BitConverter.ToInt16(stored.Slice(i * 2, 2)) / 32768f;
        Assert.Equal(expected, played);
    }

    [Fact]
    public void Half_the_gain_is_6_dB_less_and_stays_for_the_next_file_and_after_a_seek()
    {
        var path = TestMedia.WriteToneWav(_folder, "tone.wav", Rate, 4 * Rate);
        using var engine = new AudioEngine(_capture, NullLogger<AudioEngine>.Instance);
        double PlayedLevel()
        {
            Assert.Equal(AudioError.None, engine.Play());
            AudioEngineTests.Take(_capture, RampFrames);
            return Decibels(AudioEngineTests.Take(_capture, Rate / 2));
        }

        Assert.Equal(AudioError.None, engine.Open(path).Error);
        var full = PlayedLevel();
        engine.SetVolume(0.5);
        Assert.Equal(-6.02, PlayedLevel() - full, 0.05);
        engine.Seek(TimeSpan.FromSeconds(2));
        Assert.Equal(-6.02, PlayedLevel() - full, 0.05);
        Assert.Equal(AudioError.None, engine.Open(path).Error);
        Assert.Equal(-6.02, PlayedLevel() - full, 0.05);
    }

    /// <summary>The level (RMS) of <paramref name="samples"/> relative to full scale.</summary>
    private static double Decibels(float[] samples) => 10 * Math.Log10(samples.Average(sample => (double)sample * sample));
}
