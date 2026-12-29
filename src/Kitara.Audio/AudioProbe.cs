namespace Kitara.Audio;

/// <summary>A file's audio properties as Kitara's FFmpeg reads them from its headers.</summary>
/// <param name="Codec">FFmpeg's codec name, for example "flac" or "pcm_s16le".</param>
/// <param name="BitDepth">Bits per sample of a lossless stream; 0 for lossy codecs or when unknown.</param>
/// <param name="Bitrate">In kbit/s (the stream's, else the whole file's); 0 when unknown.</param>
/// <param name="Duration">From the container, or counted from the packets of a raw stream (ADTS AAC, MP3 without a Xing header); zero when unknown.</param>
public sealed record AudioProbeInfo(string Codec, int SampleRate, int Channels, int BitDepth, int Bitrate, TimeSpan Duration);

/// <summary>The typed result of <see cref="AudioProbe.Probe"/>.</summary>
/// <param name="Error">None, or why the file could not be probed (the same errors as opening it to play).</param>
/// <param name="Info">The properties; null when <paramref name="Error"/> is not None.</param>
/// <param name="Message">A human-readable detail, or null.</param>
public sealed record AudioProbeResult(AudioError Error, AudioProbeInfo? Info, string? Message);

/// <summary>
/// Reads a file's audio properties with Kitara's FFmpeg without decoding it: the Library uses it
/// for files whose tags reader gives no properties. Thread-safe: every call opens its own file.
/// </summary>
public static class AudioProbe
{
    /// <summary>Probes the file at <paramref name="path"/>. Never throws for a bad file: the result says why.</summary>
    public static AudioProbeResult Probe(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var open = FFmpegDecoder.Open(path, CancellationToken.None, out var decoder);
        if (decoder is null) return new AudioProbeResult(open.Error == AudioError.None ? AudioError.UnreadableFile : open.Error, null, open.Message);
        using (decoder)
        {
            var info = open.File!;
            var (bitDepth, bitrate) = decoder.StreamDetails();
            // A raw stream's length is a bit-rate guess; counting its packets (demuxing only) is exact.
            var duration = info.DurationEstimated
                ? FFmpegDecoder.PacketDuration(path, decoder.StreamIndex, CancellationToken.None) ?? info.Duration
                : info.Duration;
            return new AudioProbeResult(
                AudioError.None,
                new AudioProbeInfo(info.Codec, info.SampleRate, info.Channels, bitDepth, bitrate, duration),
                null);
        }
    }
}
