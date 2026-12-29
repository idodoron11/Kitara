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
        const int channels = 2, bytesPerSample = 2;
        var dataBytes = frames * channels * bytesPerSample;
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
        BinaryPrimitives.WriteInt16LittleEndian(span[32..], channels * bytesPerSample);
        BinaryPrimitives.WriteInt16LittleEndian(span[34..], bytesPerSample * 8);
        "data"u8.CopyTo(span[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[40..], dataBytes);
        for (var i = 0; i < frames; i++)
        {
            var (left, right) = frameAt(i);
            BinaryPrimitives.WriteInt16LittleEndian(span[(44 + i * 4)..], left);
            BinaryPrimitives.WriteInt16LittleEndian(span[(46 + i * 4)..], right);
        }
        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }
}
