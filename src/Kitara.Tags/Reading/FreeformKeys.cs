using Kitara.Fields;

namespace Kitara.Tags.Reading;

/// <summary>Where one tag key's values go: the field, how they are read, and the rank among aliases (0 = primary).</summary>
internal readonly record struct KeyMapping(ValueKind Kind, FieldCode Code, FieldCode Second = FieldCode.None, int Rank = 0);

/// <summary>
/// The built-in key names of the freeform tag formats (LT-26 "Key names read and written per format"
/// and the aliases accepted when reading any freeform format): APEv2 items, Vorbis comments, ID3
/// <c>TXXX</c> descriptions, MP4 <c>----</c> names and the WMA attributes MusicBee names without a
/// <c>WM/</c> prefix. Keys compare ignoring case. Configured extra-tag mappings are milestone 10's.
/// </summary>
internal static class FreeformKeys
{
    private const int Alias = 1;

    private static readonly Dictionary<string, KeyMapping> Keys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["TITLE"] = new(ValueKind.Text, FieldCode.Title),
        ["ARTIST"] = new(ValueKind.Text, FieldCode.Artist),
        ["ALBUM"] = new(ValueKind.Text, FieldCode.Album),
        ["ALBUMARTIST"] = new(ValueKind.Text, FieldCode.AlbumArtist),
        ["ALBUM ARTIST"] = new(ValueKind.Text, FieldCode.AlbumArtist),
        ["BAND"] = new(ValueKind.Text, FieldCode.AlbumArtist, Rank: Alias),
        ["COMPOSER"] = new(ValueKind.Text, FieldCode.Composer),
        ["CONDUCTOR"] = new(ValueKind.Text, FieldCode.Conductor),
        ["LYRICIST"] = new(ValueKind.Text, FieldCode.Lyricist),
        ["GENRE"] = new(ValueKind.Genre, FieldCode.Genre),
        ["YEAR"] = new(ValueKind.Date, FieldCode.Year),
        ["DATE"] = new(ValueKind.Date, FieldCode.Year),
        ["TRACK"] = new(ValueKind.NumberPair, FieldCode.TrackNo, FieldCode.TrackCount),
        ["TRACKNUMBER"] = new(ValueKind.NumberPair, FieldCode.TrackNo, FieldCode.TrackCount),
        ["TRACKTOTAL"] = new(ValueKind.Number, FieldCode.TrackCount),
        ["TOTALTRACKS"] = new(ValueKind.Number, FieldCode.TrackCount, Rank: Alias),
        ["DISC"] = new(ValueKind.NumberPair, FieldCode.DiscNo, FieldCode.DiscCount),
        ["DISCNUMBER"] = new(ValueKind.NumberPair, FieldCode.DiscNo, FieldCode.DiscCount),
        ["DISCTOTAL"] = new(ValueKind.Number, FieldCode.DiscCount),
        ["TOTALDISCS"] = new(ValueKind.Number, FieldCode.DiscCount, Rank: Alias),
        ["COMMENT"] = new(ValueKind.Text, FieldCode.Comment),
        ["CONTENTGROUP"] = new(ValueKind.Text, FieldCode.Grouping),
        ["GROUPING"] = new(ValueKind.Text, FieldCode.Grouping, Rank: Alias),
        ["CONTENT GROUP"] = new(ValueKind.Text, FieldCode.Grouping, Rank: Alias),
        ["PUBLISHER"] = new(ValueKind.Text, FieldCode.Publisher),
        ["ORGANIZATION"] = new(ValueKind.Text, FieldCode.Publisher),
        ["LABEL"] = new(ValueKind.Text, FieldCode.Publisher, Rank: Alias),
        ["BPM"] = new(ValueKind.Number, FieldCode.BeatsPerMin),
        ["TEMPO"] = new(ValueKind.Text, FieldCode.Tempo),
        ["TEMPODESCRIPTION"] = new(ValueKind.Text, FieldCode.Tempo),
        ["MOOD"] = new(ValueKind.Text, FieldCode.Mood),
        ["OCCASION"] = new(ValueKind.Text, FieldCode.Occasion),
        ["QUALITY"] = new(ValueKind.Text, FieldCode.Quality),
        ["KEYWORDS"] = new(ValueKind.Text, FieldCode.Keywords),
        ["ORIGIN"] = new(ValueKind.Text, FieldCode.Origin),
        ["ORIGIN WEBSITE"] = new(ValueKind.Text, FieldCode.Origin),
        ["WWWAUDIOSOURCE"] = new(ValueKind.Text, FieldCode.Origin),
        ["LYRICS"] = new(ValueKind.Text, FieldCode.Lyrics),
        ["UNSYNCEDLYRICS"] = new(ValueKind.Text, FieldCode.Lyrics, Rank: Alias),
        ["UNSYNCED LYRICS"] = new(ValueKind.Text, FieldCode.Lyrics, Rank: Alias),
        ["CUESHEET"] = new(ValueKind.Text, FieldCode.FileCueSheet),
        ["COMPILATION"] = new(ValueKind.Boolean, FieldCode.CompilationFlag),
        ["WORK"] = new(ValueKind.Text, FieldCode.Work),
        ["MOVEMENTNAME"] = new(ValueKind.Text, FieldCode.MovementName),
        ["MVNM"] = new(ValueKind.Text, FieldCode.MovementName, Rank: Alias),
        ["MOVEMENT"] = new(ValueKind.NumberPair, FieldCode.MovementNo, FieldCode.MovementCount),
        ["MVIN"] = new(ValueKind.NumberPair, FieldCode.MovementNo, FieldCode.MovementCount, Rank: Alias),
        ["MOVEMENTTOTAL"] = new(ValueKind.Number, FieldCode.MovementCount),
        ["SHOWMOVEMENT"] = new(ValueKind.Boolean, FieldCode.ShowMovement),
        ["LANGUAGE"] = new(ValueKind.Text, FieldCode.Language),
        ["ORIGARTIST"] = new(ValueKind.Text, FieldCode.OriginalArtist),
        ["ORIGYEAR"] = new(ValueKind.Date, FieldCode.OriginalYear),
        ["ORIGINALYEAR"] = new(ValueKind.Date, FieldCode.OriginalYear, Rank: Alias),
        ["ENCODER"] = new(ValueKind.Text, FieldCode.Encoder),
        ["MUSICIANCREDITS"] = new(ValueKind.Text, FieldCode.MusicianCredits),
        ["MUSICIANCREDITSLIST"] = new(ValueKind.Text, FieldCode.MusicianCredits, Rank: Alias),
        ["ALBUMARTISTSORTORDER"] = new(ValueKind.Text, FieldCode.SortAlbumArtist),
        ["ARTISTSORTORDER"] = new(ValueKind.Text, FieldCode.SortArtist),
        ["COMPOSERSORTORDER"] = new(ValueKind.Text, FieldCode.SortComposer),
        ["REPLAYGAIN_TRACK_GAIN"] = new(ValueKind.Gain, FieldCode.ReplayGainTrack),
        ["REPLAYGAIN_ALBUM_GAIN"] = new(ValueKind.Gain, FieldCode.ReplayGainAlbum),
        ["R128_TRACK_GAIN"] = new(ValueKind.R128Gain, FieldCode.ReplayGainTrack, Rank: Alias),
        ["R128_ALBUM_GAIN"] = new(ValueKind.R128Gain, FieldCode.ReplayGainAlbum, Rank: Alias),
        ["RATING"] = new(ValueKind.Rating100, FieldCode.Rating),
        ["RATE"] = new(ValueKind.Rating100, FieldCode.Rating),
        ["RATING WMP"] = new(ValueKind.RatingWmp, FieldCode.Rating, Rank: Alias),
        ["ALBUM RATING"] = new(ValueKind.Rating100, FieldCode.RatingAlbum),
        ["ALBUMRATING"] = new(ValueKind.Rating100, FieldCode.RatingAlbum),
        ["LOVE RATING"] = new(ValueKind.Text, FieldCode.RatingLoveBan),
        ["LOVERATING"] = new(ValueKind.Text, FieldCode.RatingLoveBan),
    };

    /// <summary>Keys that carry pictures (artwork is milestone 12's): neither a field nor OtherTags.</summary>
    private static readonly HashSet<string> Ignored = new(StringComparer.OrdinalIgnoreCase)
    {
        "METADATA_BLOCK_PICTURE", "COVERART", "COVERARTMIME", "COVERARTTYPE", "COVER ART (FRONT)", "COVER ART (BACK)",
    };

    public static bool TryGet(string key, out KeyMapping mapping) => Keys.TryGetValue(key.Trim(), out mapping);

    public static bool IsIgnored(string key) => Ignored.Contains(key.Trim());

    /// <summary>
    /// Reads one freeform key into <paramref name="fields"/>: through its mapping (ranked below a
    /// native frame by <paramref name="rankOffset"/>), or into OtherTags as <paramref name="otherKey"/>.
    /// </summary>
    public static void Read(BlockFields fields, string key, IReadOnlyList<string?> values, string otherKey, int rankOffset = 0)
    {
        if (IsIgnored(key)) return;
        if (TryGet(key, out var mapping))
        {
            fields.Map(otherKey, values, mapping.Kind, mapping.Code, mapping.Second, mapping.Rank + rankOffset);
        }
        else
        {
            fields.Other(otherKey, values);
        }
    }
}
