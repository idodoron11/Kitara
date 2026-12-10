using Kitara.Fields;
using TagLib.Mpeg4;

namespace Kitara.Tags.Reading;

/// <summary>
/// Reads MP4 metadata atoms (iTunes <c>ilst</c>) by LT-26's MP4 atom list; <c>----</c> freeform
/// atoms go through the freeform key list by their name. Pictures are left out.
/// </summary>
internal static class Mp4Reader
{
    private static readonly Dictionary<string, KeyMapping> Atoms = new(StringComparer.Ordinal)
    {
        ["©nam"] = new(ValueKind.Text, FieldCode.Title),
        ["©ART"] = new(ValueKind.Text, FieldCode.Artist),
        ["aART"] = new(ValueKind.Text, FieldCode.AlbumArtist),
        ["©alb"] = new(ValueKind.Text, FieldCode.Album),
        ["©wrt"] = new(ValueKind.Text, FieldCode.Composer),
        ["©con"] = new(ValueKind.Text, FieldCode.Conductor),
        ["©gen"] = new(ValueKind.Genre, FieldCode.Genre),
        ["©day"] = new(ValueKind.Date, FieldCode.Year),
        ["©cmt"] = new(ValueKind.Text, FieldCode.Comment),
        ["©grp"] = new(ValueKind.Text, FieldCode.Grouping),
        ["©lyr"] = new(ValueKind.Text, FieldCode.Lyrics),
        ["©wrk"] = new(ValueKind.Text, FieldCode.Work),
        ["©mvn"] = new(ValueKind.Text, FieldCode.MovementName),
        ["©too"] = new(ValueKind.Text, FieldCode.Encoder),
        ["labl"] = new(ValueKind.Text, FieldCode.Publisher),
        ["rate"] = new(ValueKind.Rating100, FieldCode.Rating),
        ["soaa"] = new(ValueKind.Text, FieldCode.SortAlbumArtist),
        ["soal"] = new(ValueKind.Text, FieldCode.SortAlbum),
        ["soar"] = new(ValueKind.Text, FieldCode.SortArtist),
        ["soco"] = new(ValueKind.Text, FieldCode.SortComposer),
        ["sonm"] = new(ValueKind.Text, FieldCode.SortTitle),
    };

    /// <summary>Atoms holding a big-endian integer.</summary>
    private static readonly Dictionary<string, KeyMapping> IntegerAtoms = new(StringComparer.Ordinal)
    {
        ["tmpo"] = new(ValueKind.Number, FieldCode.BeatsPerMin),
        ["cpil"] = new(ValueKind.Boolean, FieldCode.CompilationFlag),
        ["shwm"] = new(ValueKind.Boolean, FieldCode.ShowMovement),
        ["©mvi"] = new(ValueKind.Number, FieldCode.MovementNo),
        ["©mvc"] = new(ValueKind.Number, FieldCode.MovementCount),
        ["tvsn"] = new(ValueKind.Number, FieldCode.VideoSeason),
        ["tves"] = new(ValueKind.Number, FieldCode.VideoEpisode),
        ["gnre"] = new(ValueKind.Genre, FieldCode.Genre, Rank: 1), // ID3v1 genre number + 1
    };

    private static readonly HashSet<string> Ignored = new(StringComparer.Ordinal) { "covr" };

    public static BlockFields Read(AppleTag tag)
    {
        var fields = new BlockFields();
        foreach (var box in tag)
        {
            var type = box.BoxType.ToString(TagLib.StringType.Latin1);
            var data = box.Children.OfType<AppleDataBox>().ToList();
            if (type == "----")
            {
                var mean = box.Children.OfType<AppleAdditionalInfoBox>().FirstOrDefault(b => b.BoxType == "mean")?.Text ?? "";
                var name = box.Children.OfType<AppleAdditionalInfoBox>().FirstOrDefault(b => b.BoxType == "name")?.Text ?? "";
                FreeformKeys.Read(fields, name, data.Select(TextOf).ToList(), $"----:{mean}:{name}");
            }
            else if (type is "trkn" or "disk")
            {
                ReadPair(fields, data, type == "trkn" ? FieldCode.TrackNo : FieldCode.DiscNo, type == "trkn" ? FieldCode.TrackCount : FieldCode.DiscCount);
            }
            else if (IntegerAtoms.TryGetValue(type, out var integer))
            {
                var values = data.Select(d => TextOf(d) ?? Integer(d.Data)?.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToList();
                if (type == "gnre") values = values.Select(v => int.TryParse(v, out var g) && g > 0 ? (g - 1).ToString(System.Globalization.CultureInfo.InvariantCulture) : null).ToList();
                fields.Map(type, values, integer.Kind, integer.Code, integer.Second, integer.Rank);
            }
            else if (Atoms.TryGetValue(type, out var mapping))
            {
                fields.Map(type, data.Select(TextOf).ToList(), mapping.Kind, mapping.Code, mapping.Second, mapping.Rank);
            }
            else if (!Ignored.Contains(type))
            {
                fields.Other(type, data.Select(TextOf));
            }
        }

        return fields;
    }

    /// <summary><c>trkn</c>/<c>disk</c>: 2 reserved bytes, the number and the total as 16-bit big-endian.</summary>
    private static void ReadPair(BlockFields fields, List<AppleDataBox> data, FieldCode number, FieldCode total)
    {
        var bytes = data.FirstOrDefault()?.Data;
        if (bytes is null || bytes.Count < 4) return;
        var n = bytes.Mid(2, 2).ToUShort();
        if (n > 0) fields.Set(number, FieldValue.FromNumber(n));
        if (bytes.Count >= 6 && bytes.Mid(4, 2).ToUShort() is var t and > 0) fields.Set(total, FieldValue.FromNumber(t));
    }

    /// <summary>The box's UTF-8 text when it is flagged as text (type 1); null for binary data.</summary>
    private static string? TextOf(AppleDataBox box) =>
        box.Flags == (uint)AppleDataBox.FlagType.ContainsText ? box.Text : null;

    private static long? Integer(TagLib.ByteVector data) => data.Count switch
    {
        1 => (sbyte)data[0],
        2 => (short)data.ToUShort(),
        4 => (int)data.ToUInt(),
        8 => (long)data.ToULong(),
        _ => null,
    };
}
