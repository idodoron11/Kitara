namespace Kitara.Audio.Tests;

/// <summary>A sample of one PB-01 extension and the length of the tone it holds.</summary>
/// <param name="Aperiodic">Whether it holds the sweep (else the tone, periodic every 1/220 s).</param>
public sealed record FormatSample(string Path, TimeSpan Reference, string Origin, bool Aperiodic = false);

/// <summary>
/// One sample file per extension that PB-01 places in milestone 01: encoded during the run with
/// Kitara's own FFmpeg where it can, written directly for MP1, and copied from the committed
/// Git LFS set (Media/Committed, see ORIGIN.txt) for the rest. Every sample is 3 s of the tone.
/// </summary>
public static class FormatMedia
{
    private const int Seconds = 3;

    public static IReadOnlyList<string> Extensions { get; } =
    [
        ".mp3", ".mp3pro", ".mp2", ".mp1", ".m4a", ".m4b", ".aac", ".flac", ".spx", ".ogg", ".oga",
        ".opus", ".webm", ".mka", ".wv", ".tak", ".mpc", ".mp+", ".mpp", ".ape", ".tta", ".ac3",
        ".adx", ".wav", ".bwf", ".m2a", ".mpa", ".mla", ".aif", ".aiff", ".wma",
    ];

    private static readonly string CommittedFolder = Path.Combine(AppContext.BaseDirectory, "Media", "Committed");

    /// <summary>Makes the sample for <paramref name="extension"/> in <paramref name="folder"/>; null when its committed file is missing.</summary>
    /// <param name="sweep">Encode a rising sweep instead of the tone where the sample is encoded now (committed and MP1 samples stay periodic).</param>
    public static FormatSample? Create(string folder, string extension, bool sweep = false)
    {
        var path = Path.Combine(folder, "tone" + extension);
        FormatSample Encoded(string muxer, string encoder, int rate, params (string, string)[] options)
        {
            EncodedMedia.Write(path, muxer, encoder, rate, Seconds * rate, 0, sweep, options);
            return new FormatSample(path, TimeSpan.FromSeconds(Seconds), $"encoded now: {muxer}/{encoder} {rate} Hz", sweep);
        }
        FormatSample? Committed(string file)
        {
            var source = Path.Combine(CommittedFolder, file);
            if (!File.Exists(source)) return null;
            File.Copy(source, path);
            return new FormatSample(path, TimeSpan.FromSeconds(Seconds), "committed " + file);
        }

        return extension switch
        {
            ".flac" => Encoded("flac", "flac", 44100),
            ".wav" => Encoded("wav", "pcm_s16le", 44100),
            ".bwf" => Encoded("wav", "pcm_s16le", 48000, ("write_bext", "1")),
            ".aif" or ".aiff" => Encoded("aiff", "pcm_s16be", 44100),
            ".m4a" => Encoded("ipod", "aac", 44100),
            ".m4b" => Encoded("ipod", "aac", 48000),
            ".aac" => Encoded("adts", "aac", 44100),
            ".ogg" => Encoded("ogg", "vorbis", 44100),
            ".oga" => Encoded("ogg", "flac", 48000),
            ".opus" => Encoded("ogg", "opus", 48000),
            ".webm" => Encoded("webm", "opus", 48000),
            ".mka" => Encoded("matroska", "vorbis", 44100),
            ".wv" => Encoded("wv", "wavpack", 44100),
            ".tta" => Encoded("tta", "tta", 44100),
            ".ac3" => Encoded("ac3", "ac3", 48000),
            ".adx" => Encoded("adx", "adpcm_adx", 44100),
            ".wma" => Encoded("asf", "wmav2", 44100),
            ".mp2" => Encoded("mp2", "mp2", 44100),
            ".mpa" => Encoded("mp2", "mp2", 48000),
            ".m2a" => Encoded("mp2", "mp2", 32000),
            // .mla is an open question in PB-01 (playback.md Q12); taken as MPEG audio, like .mpa.
            ".mla" => Encoded("mp2", "mp2", 44100),
            ".mp1" => new FormatSample(Mpeg1Layer1.Write(path, Seconds * Mpeg1Layer1.SampleRate / Mpeg1Layer1.FramesPerMpegFrame),
                                       TimeSpan.FromSeconds(Seconds), "written now: MPEG-1 Layer I"),
            ".mp3" or ".mp3pro" => Committed("tone.mp3"), // MP3PRO plays as plain MP3
            ".spx" => Committed("tone.spx"),
            ".mpc" or ".mp+" or ".mpp" => Committed("tone.mpc"),
            ".tak" => Committed("tone.tak"),
            ".ape" => Committed("tone.ape"),
            _ => throw new ArgumentOutOfRangeException(nameof(extension), extension, "not a milestone 01 extension"),
        };
    }
}
