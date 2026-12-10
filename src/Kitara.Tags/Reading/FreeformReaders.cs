using Kitara.Fields;

namespace Kitara.Tags.Reading;

/// <summary>Reads an ID3v1 tag: title, artist, album, year, comment, track and genre.</summary>
internal static class Id3v1Reader
{
    public static BlockFields Read(TagLib.Id3v1.Tag tag)
    {
        var fields = new BlockFields();
        fields.Map("Title", [tag.Title], ValueKind.Text, FieldCode.Title);
        fields.Map("Artist", tag.Performers, ValueKind.Text, FieldCode.Artist);
        fields.Map("Album", [tag.Album], ValueKind.Text, FieldCode.Album);
        if (tag.Year > 0) fields.Set(FieldCode.Year, FieldValue.FromDate(new DateTime((int)tag.Year, 1, 1), DatePrecision.Year));
        fields.Map("Comment", [tag.Comment], ValueKind.Text, FieldCode.Comment);
        if (tag.Track > 0) fields.Set(FieldCode.TrackNo, FieldValue.FromNumber(tag.Track));
        fields.Map("Genre", tag.Genres, ValueKind.Text, FieldCode.Genre);
        return fields;
    }
}

/// <summary>Reads a DSDIFF DIIN chunk: DITI is the Title, DIAR the Artist (LT-26).</summary>
internal static class DiinReader
{
    public static BlockFields Read(TagLib.Dsdiff.DiinTag tag)
    {
        var fields = new BlockFields();
        fields.Map("DITI", [tag.Title], ValueKind.Text, FieldCode.Title);
        fields.Map("DIAR", [tag.Artist], ValueKind.Text, FieldCode.Artist);
        return fields;
    }
}

/// <summary>Reads an APEv2 tag's text items by LT-26's APEv2 key list; binary and locator items are left out.</summary>
internal static class ApeReader
{
    public static BlockFields Read(TagLib.Ape.Tag tag)
    {
        var fields = new BlockFields();
        foreach (var key in tag)
        {
            var item = tag.GetItem(key);
            if (item is null || item.Type != TagLib.Ape.ItemType.Text) continue;
            FreeformKeys.Read(fields, key, item.ToStringArray(), key);
        }

        return fields;
    }
}

/// <summary>Reads a Vorbis comment (Ogg Vorbis, Opus, FLAC) by LT-26's Vorbis key list and aliases.</summary>
internal static class XiphReader
{
    public static BlockFields Read(TagLib.Ogg.XiphComment comment)
    {
        var fields = new BlockFields();
        foreach (var key in comment)
        {
            var values = comment.GetField(key);
            if (string.Equals(key, "DESCRIPTION", StringComparison.OrdinalIgnoreCase))
            {
                // DESCRIPTION is a comment alias in Vorbis comments only (LT-26).
                fields.Map(key, values, ValueKind.Text, FieldCode.Comment, rank: 1);
                continue;
            }

            FreeformKeys.Read(fields, key, values, key);
        }

        return fields;
    }
}
