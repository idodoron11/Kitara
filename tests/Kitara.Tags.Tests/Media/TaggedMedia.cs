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
/// Tagged test media, made during the run: the tone from Kitara's FFmpeg (FLAC) or the committed
/// tone (MP3, Media/Committed in the Audio tests), with tags written through the TagLib# fork's
/// own API. Test setup only; Kitara never writes tags in milestone 02.
/// </summary>
public static class TaggedMedia
{
    /// <summary>3 s of tone: every file is over the 20 KB scan threshold.</summary>
    public const int Seconds = 3;

    private static readonly string CommittedTone = Path.Combine(AppContext.BaseDirectory, "Media", "Committed", "tone.mp3");

    /// <summary>The committed 3 s, 44.1 kHz, 128 kbit/s MP3 tone with an ID3v2 tag.</summary>
    public static string Mp3(string folder, string name, TestTags tags)
    {
        var path = Path.Combine(folder, name);
        File.Copy(CommittedTone, path);
        Write(path, tags, TagLib.TagTypes.Id3v2);
        return path;
    }

    /// <summary>3 s of 44.1 kHz 16-bit stereo tone as FLAC with a Vorbis comment.</summary>
    public static string Flac(string folder, string name, TestTags tags)
    {
        var path = Path.Combine(folder, name);
        EncodedMedia.Write(path, "flac", "flac", 44100, Seconds * 44100);
        Write(path, tags, TagLib.TagTypes.Xiph);
        return path;
    }

    private static void Write(string path, TestTags tags, TagLib.TagTypes type)
    {
        using var file = TagLib.File.Create(path);
        var tag = file.GetTag(type, create: true);
        tag.Title = tags.Title;
        tag.Performers = tags.Artist is null ? [] : [tags.Artist];
        tag.Album = tags.Album;
        tag.AlbumArtists = tags.AlbumArtist is null ? [] : [tags.AlbumArtist];
        tag.Year = tags.Year;
        tag.Genres = tags.Genre is null ? [] : [tags.Genre];
        tag.Disc = tags.DiscNo;
        tag.Track = tags.TrackNo;
        file.Save();
    }
}
