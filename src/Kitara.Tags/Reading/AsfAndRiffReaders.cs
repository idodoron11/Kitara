using System.Globalization;
using Kitara.Fields;
using TagLib.Asf;

namespace Kitara.Tags.Reading;

/// <summary>
/// Reads ASF (WMA) attributes by the WMA key list (<see cref="Attributes"/>): the content
/// description (title, author, description) and the extended content descriptors. Kitara's own keys
/// (<see cref="OwnTagNames.WmaPrefix"/>, prefix removed) and the keys without a <c>WM/</c> prefix go
/// through the freeform key list. Pictures and binary attributes are left out.
/// </summary>
internal static class AsfReader
{
    private static readonly Dictionary<string, KeyMapping> Attributes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["WM/AlbumTitle"] = new(ValueKind.Text, FieldCode.Album),
        ["WM/AlbumArtist"] = new(ValueKind.Text, FieldCode.AlbumArtist),
        ["WM/Year"] = new(ValueKind.Date, FieldCode.Year),
        ["WM/TrackNumber"] = new(ValueKind.NumberPair, FieldCode.TrackNo, FieldCode.TrackCount),
        ["TotalTracks"] = new(ValueKind.Number, FieldCode.TrackCount),
        ["WM/PartOfSet"] = new(ValueKind.NumberPair, FieldCode.DiscNo, FieldCode.DiscCount),
        ["foobar2000/TOTALDISCS"] = new(ValueKind.Number, FieldCode.DiscCount),
        ["WM/Genre"] = new(ValueKind.Genre, FieldCode.Genre),
        ["WM/ContentGroupDescription"] = new(ValueKind.Text, FieldCode.Grouping),
        ["WM/BeatsPerMinute"] = new(ValueKind.Number, FieldCode.BeatsPerMin),
        ["WM/Conductor"] = new(ValueKind.Text, FieldCode.Conductor),
        ["WM/Composer"] = new(ValueKind.Text, FieldCode.Composer),
        ["WM/Writer"] = new(ValueKind.Text, FieldCode.Lyricist),
        ["WM/Lyrics"] = new(ValueKind.Text, FieldCode.Lyrics),
        ["WM/Publisher"] = new(ValueKind.Text, FieldCode.Publisher),
        ["WM/Mood"] = new(ValueKind.Text, FieldCode.Mood),
        ["WM/AudioSourceURL"] = new(ValueKind.Text, FieldCode.Origin),
        ["WM/SharedUserRating"] = new(ValueKind.RatingWmp, FieldCode.Rating),
        ["UserRating"] = new(ValueKind.RatingWmp, FieldCode.Rating, Rank: 1),
        ["WM/EncodedBy"] = new(ValueKind.Text, FieldCode.Encoder),
    };

    private static readonly HashSet<string> Ignored = new(StringComparer.OrdinalIgnoreCase) { "WM/Picture" };

    public static BlockFields Read(Tag tag)
    {
        var fields = new BlockFields();
        var description = tag.ContentDescriptionObject;
        fields.Map("Title", [description.Title], ValueKind.Text, FieldCode.Title);
        fields.Map("Author", [description.Author], ValueKind.Text, FieldCode.Artist);
        fields.Map("Description", [description.Description], ValueKind.Text, FieldCode.Comment);
        foreach (var group in tag.GroupBy(descriptor => descriptor.Name, StringComparer.OrdinalIgnoreCase))
        {
            var name = group.Key;
            if (Ignored.Contains(name)) continue;
            var values = group.Select(Text).Where(text => text is not null).ToList();
            if (Attributes.TryGetValue(name, out var mapping))
            {
                fields.Map(name, values, mapping.Kind, mapping.Code, mapping.Second, mapping.Rank);
            }
            else
            {
                var key = name.StartsWith(OwnTagNames.WmaPrefix, StringComparison.OrdinalIgnoreCase) ? name[OwnTagNames.WmaPrefix.Length..] : name;
                FreeformKeys.Read(fields, key, values, name);
            }
        }

        return fields;
    }

    private static string? Text(ContentDescriptor descriptor) => descriptor.Type switch
    {
        DataType.Unicode => descriptor.ToString(),
        DataType.DWord => descriptor.ToDWord().ToString(CultureInfo.InvariantCulture),
        DataType.QWord => descriptor.ToQWord().ToString(CultureInfo.InvariantCulture),
        DataType.Word => descriptor.ToWord().ToString(CultureInfo.InvariantCulture),
        DataType.Bool => descriptor.ToBool() ? "1" : "0",
        _ => null, // binary
    };
}

/// <summary>
/// Reads a WAV file's RIFF LIST/INFO chunk by its key list. The fields of <c>IMUS</c>,
/// <c>ICMS</c>, <c>IWRI</c>, <c>ITCH</c>, <c>TORG</c> and <c>IRTD</c> follow common usage rather than
/// a standard; see <see cref="Keys"/>. Other standard INFO keys go to OtherTags.
/// </summary>
internal static class RiffInfoReader
{
    private static readonly (string Id, KeyMapping? Mapping)[] Keys =
    [
        ("INAM", new(ValueKind.Text, FieldCode.Title)),
        ("IART", new(ValueKind.Text, FieldCode.Artist)),
        ("IPRD", new(ValueKind.Text, FieldCode.Album)),
        ("IGNR", new(ValueKind.Genre, FieldCode.Genre)),
        ("ICMT", new(ValueKind.Text, FieldCode.Comment)),
        ("IMUS", new(ValueKind.Text, FieldCode.Composer)), // "music by"
        ("ICMS", new(ValueKind.Text, FieldCode.Composer, Rank: 1)), // "commissioned"; a guess, so below IMUS
        ("IWRI", new(ValueKind.Text, FieldCode.Lyricist)), // "written by"
        ("ITCH", new(ValueKind.Text, FieldCode.Encoder)), // "technician"
        ("iaar", new(ValueKind.Text, FieldCode.AlbumArtist)),
        ("IAAR", new(ValueKind.Text, FieldCode.AlbumArtist, Rank: 1)),
        ("itrk", new(ValueKind.NumberPair, FieldCode.TrackNo, FieldCode.TrackCount)),
        ("ITRK", new(ValueKind.NumberPair, FieldCode.TrackNo, FieldCode.TrackCount, Rank: 1)),
        ("IPRT", new(ValueKind.NumberPair, FieldCode.TrackNo, FieldCode.TrackCount, Rank: 2)),
        ("ICRD", new(ValueKind.Date, FieldCode.Year)),
        ("TORG", new(ValueKind.Text, FieldCode.Publisher)), // "organisation"
        ("IRTD", new(ValueKind.Rating100, FieldCode.Rating)),
        ("iurl", null), ("ISFT", null), ("ICOP", null), ("IENG", null), ("ISRC", null), ("IKEY", null),
        ("ISBJ", null), ("ISRF", null), ("IMED", null), ("IARL", null), ("ICRP", null), ("IDIM", null),
        ("IDPI", null), ("ILGT", null), ("IPLT", null), ("ISHP", null), ("ISMP", null), ("IDIT", null),
        ("ILNG", null), ("ISTR", null), ("IWEB", null),
    ];

    public static BlockFields Read(TagLib.Riff.InfoTag tag)
    {
        var fields = new BlockFields();
        foreach (var (id, mapping) in Keys)
        {
            var values = tag.GetValuesAsStrings(id);
            if (values.Length == 0) continue;
            if (mapping is { } m) fields.Map(id, values, m.Kind, m.Code, m.Second, m.Rank);
            else fields.Other(id, values);
        }

        return fields;
    }
}
