using TagLib;

namespace Kitara.Tags.Reading;

/// <summary>
/// Which tag blocks Kitara reads for each file type, in order of preference per <b>Field</b>
/// (LT-25's tag-format column), and the reader for each block. A type reads only its own tag
/// formats: APEv2 types ignore ID3, FLAC reads only its Vorbis comment, and types with no tag
/// format (<c>.aac</c>, <c>.mka</c>, <c>.webm</c>…) get no tag fields.
/// To add a file type: add its extension to a family here. To add a tag format: add a
/// <see cref="TagTypes"/> value to a family and its reader to <see cref="Readers"/>.
/// </summary>
internal static class TagFormats
{
    /// <summary>ID3v2 + APEv2 + ID3v1, preferred in that order (LT-25 design).</summary>
    private static readonly TagTypes[] Id3AndApe = [TagTypes.Id3v2, TagTypes.Ape, TagTypes.Id3v1];

    /// <summary>Only the APEv2 tag at the end of the file; ID3 tags are not read (LT-25).</summary>
    private static readonly TagTypes[] Ape = [TagTypes.Ape];

    private static readonly TagTypes[] Xiph = [TagTypes.Xiph];

    private static readonly TagTypes[] Mp4 = [TagTypes.Apple];

    private static readonly TagTypes[] Asf = [TagTypes.Asf];

    /// <summary>The <c>ID3 </c> chunk, then the LIST/INFO chunk (Kitara's choice: ID3 holds more).</summary>
    private static readonly TagTypes[] Wav = [TagTypes.Id3v2, TagTypes.RiffInfo];

    private static readonly TagTypes[] Aiff = [TagTypes.Id3v2];

    private static readonly Dictionary<string, TagTypes[]> ByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".mp3"] = Id3AndApe, [".mp2"] = Id3AndApe, [".mp1"] = Id3AndApe,
        [".dsd"] = Id3AndApe, [".dsf"] = Id3AndApe, [".dff"] = Id3AndApe,
        [".wv"] = Ape, [".tak"] = Ape, [".ofr"] = Ape, [".ofs"] = Ape, [".mpc"] = Ape, [".mp+"] = Ape,
        [".mpp"] = Ape, [".ape"] = Ape, [".tta"] = Ape, [".ac3"] = Ape,
        [".flac"] = Xiph, [".spx"] = Xiph, [".ogg"] = Xiph, [".oga"] = Xiph, [".opus"] = Xiph,
        [".m4a"] = Mp4, [".m4b"] = Mp4, [".m4p"] = Mp4,
        [".wma"] = Asf,
        [".wav"] = Wav,
        [".aif"] = Aiff, [".aiff"] = Aiff,
    };

    /// <summary>The reader of each tag block type.</summary>
    private static readonly Dictionary<TagTypes, Func<Tag, BlockFields>> Readers = new()
    {
        [TagTypes.Id3v2] = tag => Id3v2Reader.Read((TagLib.Id3v2.Tag)tag),
        [TagTypes.Ape] = tag => ApeReader.Read((TagLib.Ape.Tag)tag),
        [TagTypes.Id3v1] = tag => Id3v1Reader.Read((TagLib.Id3v1.Tag)tag),
        [TagTypes.Xiph] = tag => XiphReader.Read((TagLib.Ogg.XiphComment)tag),
        [TagTypes.Apple] = tag => Mp4Reader.Read((TagLib.Mpeg4.AppleTag)tag),
        [TagTypes.Asf] = tag => AsfReader.Read((TagLib.Asf.Tag)tag),
        [TagTypes.RiffInfo] = tag => RiffInfoReader.Read((TagLib.Riff.InfoTag)tag),
    };

    /// <summary>The tag blocks read for a file with this extension, most preferred first; empty for untagged types.</summary>
    public static IReadOnlyList<TagTypes> For(string extension) =>
        ByExtension.TryGetValue(extension, out var types) ? types : [];

    /// <summary>The DSDIFF DIIN chunk's tag, or null (TagLib# has no <see cref="TagTypes"/> value for it).</summary>
    public static TagLib.Dsdiff.DiinTag? DiinOf(TagLib.File file) => (file as TagLib.Dsdiff.File)?.DiinTag;

    /// <summary>
    /// Reads the file's blocks of the given types that are on disk, most preferred first. TagLib#
    /// makes some tags in memory on open (WavPack, Musepack and Monkey's Audio get an APEv2 tag
    /// filled from the ID3 tags), so a tag not on disk is not read.
    /// </summary>
    public static List<BlockFields> ReadBlocks(TagLib.File file, IReadOnlyList<TagTypes> types)
    {
        var blocks = new List<BlockFields>(types.Count);
        var onDisk = file.TagTypesOnDisk;
        foreach (var type in types)
        {
            if (onDisk.HasFlag(type) && file.GetTag(type, create: false) is { } tag && Readers.TryGetValue(type, out var read))
            {
                blocks.Add(read(tag));
            }
        }

        // DSDIFF: the DIIN chunk's title and artist are read only when the file has no ID3v2 tag (LT-25).
        if (DiinOf(file) is { } diin && file.GetTag(TagTypes.Id3v2, create: false) is null) blocks.Add(DiinReader.Read(diin));

        return blocks;
    }
}
