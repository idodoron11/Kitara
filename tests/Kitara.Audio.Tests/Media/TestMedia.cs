using System.Buffers.Binary;

namespace Kitara.Audio.Tests;

/// <summary>
/// Test media generated during the run. Until Kitara's FFmpeg carries encoders (release
/// k2), the files are 16-bit PCM WAV written here byte by byte: a known number of
/// frames of a stereo tone (440 Hz left, 660 Hz right), so lengths and rates are exact.
/// </summary>
public static class TestMedia
{
    public static string TempFolder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "kitara-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>Writes a stereo 16-bit WAV tone of exactly <paramref name="frames"/> frames.</summary>
    public static string WriteToneWav(string folder, string name, int sampleRate, int frames, double amplitude = 0.4) =>
        WriteWav(folder, name, sampleRate, frames, i =>
        {
            var t = (double)i / sampleRate;
            return (
                (short)Math.Round(amplitude * short.MaxValue * Math.Sin(2 * Math.PI * 440 * t)),
                (short)Math.Round(amplitude * short.MaxValue * Math.Sin(2 * Math.PI * 660 * t)));
        });

    /// <summary>Writes a stereo 16-bit WAV of the frames that <paramref name="frameAt"/> gives.</summary>
    public static string WriteWav(string folder, string name, int sampleRate, int frames, Func<int, (short Left, short Right)> frameAt)
    {
        var samples = new int[frames * 2];
        for (var i = 0; i < frames; i++) (samples[i * 2], samples[(i * 2) + 1]) = frameAt(i);
        return WritePcm(folder, name, sampleRate, 16, samples);
    }

    /// <summary>Writes interleaved stereo samples, in units of their depth of 16 or 24 bits, as a WAV file.</summary>
    public static string WritePcm(string folder, string name, int sampleRate, int bits, ReadOnlySpan<int> samples)
    {
        const int channels = 2;
        var bytesPerSample = bits / 8;
        var dataBytes = samples.Length * bytesPerSample;
        var bytes = new byte[44 + dataBytes];
        var span = bytes.AsSpan();
        "RIFF"u8.CopyTo(span);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], 36 + dataBytes);
        "WAVE"u8.CopyTo(span[8..]);
        "fmt "u8.CopyTo(span[12..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(span[20..], 1); // PCM
        BinaryPrimitives.WriteInt16LittleEndian(span[22..], channels);
        BinaryPrimitives.WriteInt32LittleEndian(span[24..], sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(span[28..], sampleRate * channels * bytesPerSample);
        BinaryPrimitives.WriteInt16LittleEndian(span[32..], (short)(channels * bytesPerSample));
        BinaryPrimitives.WriteInt16LittleEndian(span[34..], (short)bits);
        "data"u8.CopyTo(span[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[40..], dataBytes);
        for (var i = 0; i < samples.Length; i++)
            for (var b = 0; b < bytesPerSample; b++) span[44 + (i * bytesPerSample) + b] = (byte)(samples[i] >> (8 * b));
        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }
}
