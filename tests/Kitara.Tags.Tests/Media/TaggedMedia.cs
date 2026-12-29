using Kitara.Audio.Tests;

namespace Kitara.Tags.Tests;

/// <summary>The basic tags a test writes into a file; null or 0 leaves a tag out.</summary>
public sealed record TestTags(
    string? Title = null,
    string? Artist = null,
    string? Album = null,
    string? AlbumArtist = null,
    uint Year = 0,
    string? Genre = null,
    uint DiscNo = 0,
    uint TrackNo = 0);

/// <summary>
/// Tagged test media, made during the run: tones from Kitara's FFmpeg or copies of the committed
/// tones (Media/Committed in the Audio and Tags tests), with tags written through the TagLib#
/// fork's own API. Test setup only; Kitara never writes tags in milestone 02.
/// </summary>
public static class TaggedMedia
{
    /// <summary>3 s of tone (6 s for Ogg Vorbis): every file is over the 20 KB scan threshold.</summary>
    public const int Seconds = 3;

    private static readonly string CommittedFolder = Path.Combine(AppContext.BaseDirectory, "Media", "Committed");

    // The fork's Speex, Ogg FLAC, DSDIFF and .dsd readers are registered, not built in.
    static TaggedMedia() => TagLib.AdditionalFormats.Register();

    /// <summary>The committed 3 s, 44.1 kHz, 128 kbit/s MP3 tone with an ID3v2 tag.</summary>
    public static string Mp3(string folder, string name, TestTags tags)
    {
        var path = Tone(folder, name);
        Write(path, tags, TagLib.TagTypes.Id3v2);
        return path;
    }

    /// <summary>3 s of 44.1 kHz 16-bit stereo tone as FLAC with a Vorbis comment.</summary>
    public static string Flac(string folder, string name, TestTags tags)
    {
        var path = Tone(folder, name);
        Write(path, tags, TagLib.TagTypes.Xiph);
        return path;
    }

    /// <summary>
    /// An untagged 3 s tone of the type <paramref name="name"/>'s extension gives: encoded now with
    /// Kitara's FFmpeg, or copied from the committed tones (MP3, APE, Musepack, TAK, Speex).
    /// </summary>
    public static string Tone(string folder, string name)
    {
        var path = Path.Combine(folder, name);
        void Encoded(string muxer, string encoder, int rate, int seconds = Seconds) =>
            EncodedMedia.Write(path, muxer, encoder, rate, seconds * rate, 0, false, 0, ("fflags", "+bitexact"));

        switch (Path.GetExtension(name).ToLowerInvariant())
        {
            case ".mp3" or ".mp3pro": File.Copy(Path.Combine(CommittedFolder, "tone.mp3"), path); break; // MP3PRO plays as plain MP3
            case ".tak": File.Copy(Path.Combine(CommittedFolder, "tone.tak"), path); break;
            case ".ape": File.Copy(Path.Combine(CommittedFolder, "tone.ape"), path); break;
            case ".mpc": File.Copy(Path.Combine(CommittedFolder, "tone.mpc"), path); break;
            case ".spx": File.Copy(Path.Combine(CommittedFolder, "tone.spx"), path); break;
            case ".oga": Encoded("ogg", "flac", 44100); break; // Ogg FLAC
            case ".flac": Encoded("flac", "flac", 44100); break;
            case ".ogg": Encoded("ogg", "vorbis", 44100, seconds: 6); break; // 3 s of the tone is under 20 KB
            case ".opus": Encoded("ogg", "opus", 48000); break;
            case ".m4a": Encoded("ipod", "aac", 44100); break;
            case ".wma": Encoded("asf", "wmav2", 44100); break;
            case ".wav": Encoded("wav", "pcm_s16le", 44100); break;
            case ".aiff": Encoded("aiff", "pcm_s16be", 44100); break;
            case ".wv": Encoded("wv", "wavpack", 44100); break;
            case ".tta": Encoded("tta", "tta", 44100); break;
            case ".ac3": Encoded("ac3", "ac3", 48000); break;
            default: throw new ArgumentOutOfRangeException(nameof(name), name, "no tone for this type");
        }

        return path;
    }

    /// <summary>A copy of a committed Tags test file (Media/Committed, see ORIGIN.txt).</summary>
    public static string Committed(string folder, string committedName, string? name = null)
    {
        var path = Path.Combine(folder, name ?? committedName);
        File.Copy(Path.Combine(CommittedFolder, committedName), path);
        return path;
    }

    /// <summary>Opens the file with the TagLib# fork, lets <paramref name="edit"/> change its tags, and saves it.</summary>
    public static string Edit(string path, Action<TagLib.File> edit)
    {
        using (var file = TagLib.File.Create(path))
        {
            edit(file);
            file.Save();
        }

        return path;
    }

    /// <summary>The file's tag of the given type, created if absent (inside <see cref="Edit"/>).</summary>
    public static T Tag<T>(this TagLib.File file, TagLib.TagTypes type) where T : TagLib.Tag =>
        (T)file.GetTag(type, create: true);

    private static void Write(string path, TestTags tags, TagLib.TagTypes type) => Edit(path, file =>
    {
        var tag = file.GetTag(type, create: true);
        tag.Title = tags.Title;
        tag.Performers = tags.Artist is null ? [] : [tags.Artist];
        tag.Album = tags.Album;
        tag.AlbumArtists = tags.AlbumArtist is null ? [] : [tags.AlbumArtist];
        tag.Year = tags.Year;
        tag.Genres = tags.Genre is null ? [] : [tags.Genre];
        tag.Disc = tags.DiscNo;
        tag.Track = tags.TrackNo;
    });
}
