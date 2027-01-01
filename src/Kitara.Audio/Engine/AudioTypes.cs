namespace Kitara.Audio;

/// <summary>How much of a file is read ahead of what is heard.</summary>
public static class BufferLengths
{
    /// <summary>1 s: what is read ahead at first, and at least.</summary>
    public static TimeSpan Normal { get; } = TimeSpan.FromSeconds(1);
}

/// <summary>Why Audio could not open or keep playing a file.</summary>
public enum AudioError
{
    None,

    /// <summary>No demuxer or decoder in Kitara's FFmpeg handles the file, or it has no audio stream.</summary>
    UnsupportedFormat,

    /// <summary>The file does not exist or cannot be read.</summary>
    UnreadableFile,

    /// <summary>The file is damaged: FFmpeg recognised it but failed to read or decode it.</summary>
    CorruptFile,

    /// <summary>The file is protected by DRM (for example FairPlay .m4p).</summary>
    ProtectedFile,

    /// <summary>No output device could be opened.</summary>
    NoOutputDevice,

    /// <summary>The output device went away while playing.</summary>
    DeviceLost,

    /// <summary>The output device opened but failed (to start, or while running).</summary>
    OutputFailed,
}

/// <summary>
/// How a file that follows overlaps the end of the one before: the gain of that falls to 0 in a straight line over
/// <paramref name="Period"/>, up to its end, while that of the new one rises from 0 to 1 in a straight line
/// over <paramref name="FadeIn"/>. Whenever the two add up to more than 1, both are divided by their sum.
/// </summary>
/// <param name="Period">How long both are heard; shorter where the end of the first is nearer than that.</param>
/// <param name="FadeIn">Zero is a ramp of 5 ms.</param>
public sealed record Crossfade(TimeSpan Period, TimeSpan FadeIn);

/// <summary>What Audio found in an opened file.</summary>
/// <param name="Path">The file's path, as given.</param>
/// <param name="Codec">FFmpeg's codec name, for example "flac" or "pcm_s16le".</param>
/// <param name="SampleRate">The file's own sample rate.</param>
/// <param name="Channels">The file's channel count.</param>
/// <param name="Duration">The file's duration, from the container (zero when the container does not say).</param>
/// <param name="DurationEstimated">
/// True when <paramref name="Duration"/> is FFmpeg's guess from the bit rate (raw streams such as ADTS
/// AAC or MP3 without a Xing header): the exact length follows in <see cref="IAudioEngine.DurationChanged"/>.
/// </param>
public sealed record AudioFileInfo(string Path, string Codec, int SampleRate, int Channels, TimeSpan Duration, bool DurationEstimated = false);

/// <summary>The typed result of <see cref="IAudioEngine.Open"/>.</summary>
/// <param name="Error">None, or why the file could not be opened.</param>
/// <param name="File">What was opened, or would have been with an output that works; null when the file itself could not be opened.</param>
/// <param name="Message">A human-readable detail (FFmpeg's or the device's message), or null.</param>
public sealed record AudioOpenResult(AudioError Error, AudioFileInfo? File, string? Message)
{
    /// <summary>The disk holds the file up: nothing is open or prepared yet, and nothing failed. <see cref="IAudioEngine.FinishOpening"/> goes on with it.</summary>
    public bool IsOnItsWay { get; private init; }

    public bool Succeeded => Error == AudioError.None && !IsOnItsWay;

    internal static AudioOpenResult OnItsWay { get; } = new(AudioError.None, null, null) { IsOnItsWay = true };

    internal static AudioOpenResult Failed(AudioError error, string? message) => new(error, null, message);
}

/// <summary>Raised when playback of the open file fails after it started.</summary>
/// <param name="path">The file that failed, which by the time this is heard can have made way for the next; null when it was the output.</param>
public sealed class AudioFailedEventArgs(AudioError error, string message, string? path = null) : EventArgs
{
    public AudioError Error { get; } = error;

    public string Message { get; } = message;

    public string? Path { get; } = path;
}
