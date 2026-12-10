using Kitara.Audio;
using Kitara.Tags;

namespace Kitara.Library;

/// <summary>
/// Reads a file's audio properties without decoding it. The <b>Library</b> asks it for files
/// whose <b>Tags</b> come back with no audio properties (types TagLib# cannot open, and the
/// types whose tag reader reads only the tag).
/// </summary>
public interface IAudioProbe
{
    /// <summary>The file's audio properties, or null when it cannot be probed. Never throws for a bad file.</summary>
    AudioProperties? Probe(string path);
}

/// <summary>The probe of Audio's own FFmpeg (<see cref="AudioProbe"/>). Thread-safe.</summary>
public sealed class FFmpegAudioProbe : IAudioProbe
{
    /// <inheritdoc />
    public AudioProperties? Probe(string path) =>
        AudioProbe.Probe(path).Info is { } info
            ? new AudioProperties(info.Duration, info.SampleRate, info.Channels, info.BitDepth, info.Bitrate, info.Codec)
            : null;
}
