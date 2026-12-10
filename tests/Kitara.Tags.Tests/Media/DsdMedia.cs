using System.Buffers.Binary;
using System.Text;

namespace Kitara.Tags.Tests;

/// <summary>
/// Writes small DSF and DSDIFF files during the run (no FFmpeg muxer writes either, and Kitara
/// cannot play DSD before milestone 19). Both hold 0.1 s of 2.8224 MHz stereo DSD silence
/// (the idle pattern 0x69), so each file is over the 20 KB scan threshold. DSDIFF tags are
/// placed as chunks here, since the fork's DSDIFF class cannot save; DSF tags are written
/// afterwards through the fork (<see cref="TaggedMedia.Edit"/>).
/// </summary>
public static class DsdMedia
{
    public const int SampleRate = 2_822_400;
    private const int Channels = 2;
    private const int DsdBytesPerChannel = SampleRate / 8 / 10; // 0.1 s
    private const int DsfBlock = 4096;

    /// <summary>Where a DSDIFF file carries its ID3v2 tag.</summary>
    public enum Id3Place { None, Root, Prop }

    /// <summary>An untagged DSF file: the DSD, fmt and data chunks (little-endian).</summary>
    public static string Dsf(string folder, string name)
    {
        var blocks = (DsdBytesPerChannel + DsfBlock - 1) / DsfBlock;
        var data = new byte[blocks * DsfBlock * Channels];
        Array.Fill(data, (byte)0x69);
        var bytes = new byte[28 + 52 + 12 + data.Length];
        var span = bytes.AsSpan();
        "DSD "u8.CopyTo(span);
        BinaryPrimitives.WriteInt64LittleEndian(span[4..], 28);
        BinaryPrimitives.WriteInt64LittleEndian(span[12..], bytes.Length);
        BinaryPrimitives.WriteInt64LittleEndian(span[20..], 0); // no metadata
        var fmt = span[28..];
        "fmt "u8.CopyTo(fmt);
        BinaryPrimitives.WriteInt64LittleEndian(fmt[4..], 52);
        BinaryPrimitives.WriteInt32LittleEndian(fmt[12..], 1);        // format version
        BinaryPrimitives.WriteInt32LittleEndian(fmt[16..], 0);        // DSD raw
        BinaryPrimitives.WriteInt32LittleEndian(fmt[20..], 2);        // stereo
        BinaryPrimitives.WriteInt32LittleEndian(fmt[24..], Channels);
        BinaryPrimitives.WriteInt32LittleEndian(fmt[28..], SampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(fmt[32..], 1);        // bits per sample
        BinaryPrimitives.WriteInt64LittleEndian(fmt[36..], (long)DsdBytesPerChannel * 8);
        BinaryPrimitives.WriteInt32LittleEndian(fmt[44..], DsfBlock);
        var chunk = span[80..];
        "data"u8.CopyTo(chunk);
        BinaryPrimitives.WriteInt64LittleEndian(chunk[4..], 12 + data.Length);
        data.CopyTo(chunk[12..]);
        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>
    /// A DSDIFF file (big-endian chunks): FVER, PROP (FS, CHNL, CMPR), DSD sound data, then an
    /// optional DIIN chunk with DITI/DIAR, and <paramref name="tags"/> as an ID3v2 tag in an
    /// <c>ID3 </c> chunk at <paramref name="place"/>.
    /// </summary>
    public static string Dsdiff(string folder, string name, TestTags? tags = null, Id3Place place = Id3Place.Root,
                                string? diinTitle = null, string? diinArtist = null)
    {
        var id3 = tags is null || place == Id3Place.None ? null : Chunk("ID3 ", Id3v2(tags));
        var prop = Concat(
            "SND "u8.ToArray(),
            Chunk("FS  ", BigEndian32(SampleRate)),
            Chunk("CHNL", [0, Channels, .. "SLFTSRGT"u8]),
            Chunk("CMPR", [.. "DSD "u8, 14, .. "not compressed"u8]),
            place == Id3Place.Prop ? id3 : null);
        var sound = new byte[DsdBytesPerChannel * Channels];
        Array.Fill(sound, (byte)0x69);
        byte[]? diin = null;
        if (diinTitle is not null || diinArtist is not null)
        {
            diin = Chunk("DIIN", Concat(
                diinTitle is null ? null : Chunk("DITI", CountedText(diinTitle)),
                diinArtist is null ? null : Chunk("DIAR", CountedText(diinArtist))));
        }

        var form = Concat(
            "DSD "u8.ToArray(),
            Chunk("FVER", [1, 5, 0, 0]),
            Chunk("PROP", prop),
            Chunk("DSD ", sound),
            diin,
            place == Id3Place.Root ? id3 : null);
        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path, Concat(Encoding.ASCII.GetBytes("FRM8"), BigEndian64(form.Length), form));
        return path;
    }

    /// <summary>An ID3v2.4 tag rendered by the fork.</summary>
    private static byte[] Id3v2(TestTags tags)
    {
        var tag = new TagLib.Id3v2.Tag
        {
            Title = tags.Title,
            Performers = tags.Artist is null ? [] : [tags.Artist],
            Album = tags.Album,
            AlbumArtists = tags.AlbumArtist is null ? [] : [tags.AlbumArtist],
            Year = tags.Year,
            Genres = tags.Genre is null ? [] : [tags.Genre],
            Disc = tags.DiscNo,
            Track = tags.TrackNo,
        };
        return tag.Render().Data;
    }

    /// <summary>A chunk: 4-byte id, 64-bit big-endian size, data, a pad byte when the size is odd.</summary>
    private static byte[] Chunk(string id, byte[] data) =>
        Concat(Encoding.ASCII.GetBytes(id), BigEndian64(data.Length), data, data.Length % 2 == 1 ? [0] : null);

    private static byte[] CountedText(string text)
    {
        var bytes = Encoding.ASCII.GetBytes(text);
        return Concat(BigEndian32(bytes.Length), bytes);
    }

    private static byte[] BigEndian32(int value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] BigEndian64(long value)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] Concat(params byte[]?[] parts) => parts.Where(p => p is not null).SelectMany(p => p!).ToArray();
}
