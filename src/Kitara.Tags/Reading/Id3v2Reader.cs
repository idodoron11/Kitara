using System.Globalization;
using System.Text;
using Kitara.Fields;
using TagLib.Id3v2;

namespace Kitara.Tags.Reading;

/// <summary>
/// Reads an ID3v2 tag (v2.2, v2.3, v2.4; TagLib# names v2.2 and v2.3 frames by their v2.4 ids)
/// into fields by its frame list (<see cref="TextFrames"/> and the frames read below). Text frames
/// with no field, user text frames with no known description, other comments and URL frames go to
/// OtherTags; binary frames (pictures, private data, identifiers) are left out.
/// </summary>
internal static class Id3v2Reader
{
    private const int TxxxRank = 1; // a native frame wins over its TXXX alias

    private static readonly Dictionary<string, KeyMapping> TextFrames = new(StringComparer.Ordinal)
    {
        ["TIT2"] = new(ValueKind.Text, FieldCode.Title),
        ["TPE1"] = new(ValueKind.Text, FieldCode.Artist),
        ["TPE2"] = new(ValueKind.Text, FieldCode.AlbumArtist),
        ["TALB"] = new(ValueKind.Text, FieldCode.Album),
        ["TCOM"] = new(ValueKind.Text, FieldCode.Composer),
        ["TPE3"] = new(ValueKind.Text, FieldCode.Conductor),
        ["TEXT"] = new(ValueKind.Text, FieldCode.Lyricist),
        ["TCON"] = new(ValueKind.Genre, FieldCode.Genre),
        ["TDRC"] = new(ValueKind.Date, FieldCode.Year), // also TYER (+TDAT) in v2.3, TYE in v2.2
        ["TRCK"] = new(ValueKind.NumberPair, FieldCode.TrackNo, FieldCode.TrackCount),
        ["TPOS"] = new(ValueKind.NumberPair, FieldCode.DiscNo, FieldCode.DiscCount),
        ["TIT1"] = new(ValueKind.Text, FieldCode.Grouping),
        ["GRP1"] = new(ValueKind.Text, FieldCode.Grouping, Rank: 1),
        ["TPUB"] = new(ValueKind.Text, FieldCode.Publisher),
        ["TBPM"] = new(ValueKind.Number, FieldCode.BeatsPerMin),
        ["TMOO"] = new(ValueKind.Text, FieldCode.Mood),
        ["TLAN"] = new(ValueKind.Text, FieldCode.Language),
        ["TOPE"] = new(ValueKind.Text, FieldCode.OriginalArtist),
        ["TDOR"] = new(ValueKind.Date, FieldCode.OriginalYear), // also TORY in v2.3
        ["TOAL"] = new(ValueKind.Text, FieldCode.OriginalAlbum),
        ["TSOT"] = new(ValueKind.Text, FieldCode.SortTitle),
        ["TSOA"] = new(ValueKind.Text, FieldCode.SortAlbum),
        ["TSO2"] = new(ValueKind.Text, FieldCode.SortAlbumArtist),
        ["TSOP"] = new(ValueKind.Text, FieldCode.SortArtist),
        ["TSOC"] = new(ValueKind.Text, FieldCode.SortComposer),
        ["TCMP"] = new(ValueKind.Boolean, FieldCode.CompilationFlag),
        ["TSSE"] = new(ValueKind.Text, FieldCode.Encoder),
        ["MVNM"] = new(ValueKind.Text, FieldCode.MovementName),
        ["MVIN"] = new(ValueKind.NumberPair, FieldCode.MovementNo, FieldCode.MovementCount),
    };

    public static BlockFields Read(Tag tag)
    {
        var fields = new BlockFields();
        foreach (var frame in tag)
        {
            var id = frame.FrameId.ToString(TagLib.StringType.Latin1);
            switch (frame)
            {
                case UserTextInformationFrame txxx:
                    FreeformKeys.Read(fields, txxx.Description ?? "", txxx.Text, "TXXX:" + txxx.Description, TxxxRank);
                    break;
                case TextInformationFrame text when TextFrames.TryGetValue(id, out var mapping):
                    fields.Map(id, text.Text, mapping.Kind, mapping.Code, mapping.Second, mapping.Rank);
                    break;
                case TextInformationFrame text:
                    fields.Other(id, text.Text);
                    break;
                case CommentsFrame comment:
                    ReadComment(fields, comment);
                    break;
                case UnsynchronisedLyricsFrame lyrics:
                    fields.Map(id, [lyrics.Text], ValueKind.Text, FieldCode.Lyrics);
                    break;
                case SynchronisedLyricsFrame synced:
                    fields.Set(FieldCode.SynchronisedLyrics, FieldValue.FromString(TagText.Clean(Lrc(synced), multiline: true)));
                    break;
                case PopularimeterFrame popm:
                    // Kitara's own frame wins over other players' frames.
                    var rank = string.Equals(popm.User, OwnTagNames.PopmOwner, StringComparison.OrdinalIgnoreCase) ? 0 : 1;
                    fields.Set(FieldCode.Rating, FieldValue.FromRating(Ratings.FromPopm(popm.Rating)), rank);
                    break;
                case RelativeVolumeFrame rva2:
                    if (RelativeVolume.FromRva2(rva2) is { } rva2Db) fields.Set(FieldCode.RelativeVolumeAdjustment, FieldValue.FromNumber(rva2Db));
                    break;
                case UnknownFrame unknown when TextFrames.TryGetValue(id, out var mapping):
                    // MVNM and MVIN (iTunes movement frames) are text frames TagLib# does not know.
                    fields.Map(id, UnknownText(unknown.Data), mapping.Kind, mapping.Code, mapping.Second, mapping.Rank);
                    break;
                case UnknownFrame unknown when id == "RVAD":
                    if (RelativeVolume.FromRvad(unknown.Data) is { } rvadDb) fields.Set(FieldCode.RelativeVolumeAdjustment, FieldValue.FromNumber(rvadDb), 1);
                    break;
                case UserUrlLinkFrame wxxx:
                    fields.Other("WXXX:" + wxxx.Description, wxxx.Text);
                    break;
                case UrlLinkFrame url:
                    fields.Other(id, url.Text);
                    break;
            }
        }

        return fields;
    }

    private static void ReadComment(BlockFields fields, CommentsFrame comment)
    {
        var description = comment.Description ?? "";
        switch (description)
        {
            case "":
                fields.Map("COMM", [comment.Text], ValueKind.Text, FieldCode.Comment);
                break;
            case "ID3v1 Comment":
                // Some taggers copy the ID3v1 comment here; the comment without a description is the field.
                fields.Map("COMM", [comment.Text], ValueKind.Text, FieldCode.Comment, rank: 2);
                break;
            case "MusicMatch_Mood":
                fields.Map("COMM:" + description, [comment.Text], ValueKind.Text, FieldCode.Mood, rank: 2);
                break;
            case "MusicMatch_Tempo":
                fields.Map("COMM:" + description, [comment.Text], ValueKind.Text, FieldCode.Tempo, rank: 2);
                break;
            default:
                fields.Other("COMM:" + description, [comment.Text]);
                break;
        }
    }

    /// <summary>The values of a text frame body: an encoding byte, then NUL-separated text.</summary>
    private static string[] UnknownText(TagLib.ByteVector data)
    {
        if (data.Count < 2) return [];
        var encoding = data[0] switch
        {
            1 => Encoding.Unicode, // with a BOM, which GetString below honours through the preamble check
            2 => Encoding.BigEndianUnicode,
            3 => Encoding.UTF8,
            _ => Encoding.Latin1,
        };
        var bytes = data.Mid(1).Data;
        var text = data[0] == 1 && bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF
            ? Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2)
            : encoding.GetString(bytes);
        return text.TrimStart('\uFEFF').Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(value => value.TrimStart('\uFEFF')).ToArray();
    }

    /// <summary>Synchronised lyrics as LRC text: one "[mm:ss.xx]line" per entry (millisecond timestamps only).</summary>
    private static string? Lrc(SynchronisedLyricsFrame frame)
    {
        if (frame.Format != TimestampFormat.AbsoluteMilliseconds) return null;
        var builder = new StringBuilder();
        foreach (var line in frame.Text)
        {
            var time = TimeSpan.FromMilliseconds(line.Time);
            builder.Append(CultureInfo.InvariantCulture, $"[{(int)time.TotalMinutes:00}:{time.Seconds:00}.{time.Milliseconds / 10:00}]{line.Text}\n");
        }

        return builder.ToString();
    }
}
