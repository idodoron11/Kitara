using System.Globalization;
using Kitara.Fields;

namespace Kitara.Library.Storage;

/// <summary>
/// The composition rules of the <b>Derived fields</b> that depend only on one <b>Track</b>'s own
/// <b>Fields</b> (LT-06 tables b, e, f, j, k). Every other Derived field has no inputs and computes
/// to nothing, so it reads as empty until its owning milestone (<see cref="FieldDefinition.OwningMilestone"/>).
/// </summary>
/// <remarks>
/// Where LT-06 does not spell out the text, Kitara's choice is written on the rule. Milestone 02
/// reads no artist roles, so every artist value has the Artist role and the Performer, Guest and
/// Remixer splits are empty.
/// </remarks>
internal static class DerivedFields
{
    /// <summary>Joins a Multi-value field's values in composed text, as views show a list.</summary>
    private const string ListJoin = "; ";

    /// <summary>The default of <c>TagFormatDiscNo</c>.</summary>
    private const string DiscFormat = "0";

    /// <summary>The default of <c>TagFormatTrackNo</c>.</summary>
    private const string TrackFormat = "00";

    /// <summary>The default of <c>TagFormatDiscAndTrackNoSeparator</c>.</summary>
    private const string DiscTrackSeparator = "-";

    private static readonly FieldCode[] None = [];

    /// <summary>The stored fields <paramref name="code"/> is computed from; none for a field not computed yet.</summary>
    public static IReadOnlyList<FieldCode> Inputs(FieldCode code) => code switch
    {
        FieldCode.ArtistAndTitle => [FieldCode.Artist, FieldCode.Title],
        FieldCode.TrackAndTitle => [FieldCode.TrackNo, FieldCode.Title],
        FieldCode.DiscAndTrackNo => [FieldCode.DiscNo, FieldCode.TrackNo],
        FieldCode.AlbumAndYear => [FieldCode.Album, FieldCode.Year],
        FieldCode.DisplayTitle => [FieldCode.Title, FieldCode.ShowMovement, FieldCode.Work, FieldCode.MovementNo, FieldCode.MovementName],
        FieldCode.YearOnly or FieldCode.Decade => [FieldCode.Year],
        FieldCode.ArtistPeople or FieldCode.Artists or FieldCode.ArtistsWithArtistRole => [FieldCode.Artist],
        FieldCode.ComposerPeople or FieldCode.Composers => [FieldCode.Composer],
        FieldCode.Genres or FieldCode.GenreSplits => [FieldCode.Genre],
        FieldCode.HasLyrics => [FieldCode.Lyrics, FieldCode.SynchronisedLyrics],
        FieldCode.FileReplayGain => [FieldCode.ReplayGainTrack, FieldCode.ReplayGainAlbum],
        _ => None,
    };

    /// <summary>
    /// The value of <paramref name="code"/> for a Track holding <paramref name="track"/> (at least
    /// the field's <see cref="Inputs"/>): a list for the people and genre splits, one value for the
    /// others, nothing when the field is empty.
    /// </summary>
    public static IReadOnlyList<FieldValue> Compute(FieldCode code, FieldValues track) => code switch
    {
        // "Artist - Title", the text the player bar shows; either part alone when the other is missing.
        FieldCode.ArtistAndTitle => Text(Joined(Texts(track, FieldCode.Artist), " - ", track[FieldCode.Title].Text)),

        // "01. Title" (Kitara's choice: the track number as DiscAndTrackNo formats it).
        FieldCode.TrackAndTitle => Text(Joined(Number(track[FieldCode.TrackNo], TrackFormat), ". ", track[FieldCode.Title].Text)),
        FieldCode.DiscAndTrackNo => Text(DiscAndTrackNo(track)),

        // "Album [Year]", as the field's label reads; "[Year]" alone when there is no album.
        FieldCode.AlbumAndYear => Text(Joined(track[FieldCode.Album].Text, " ", YearOf(track) is { } year ? $"[{year}]" : null)),
        FieldCode.DisplayTitle => Text(DisplayTitle(track)),
        FieldCode.YearOnly => YearOf(track) is { } year ? [FieldValue.FromNumber(year)] : [],

        // "1990s" (Kitara's choice of text).
        FieldCode.Decade => YearOf(track) is { } year ? Text($"{year / 10 * 10}s") : [],
        FieldCode.ArtistPeople or FieldCode.Artists or FieldCode.ArtistsWithArtistRole => track.GetList(FieldCode.Artist),
        FieldCode.ComposerPeople or FieldCode.Composers => track.GetList(FieldCode.Composer),
        FieldCode.Genres or FieldCode.GenreSplits => track.GetList(FieldCode.Genre),
        FieldCode.HasLyrics => [FieldValue.FromBoolean(!track[FieldCode.Lyrics].IsEmpty || !track[FieldCode.SynchronisedLyrics].IsEmpty)],

        // The gain in effect under the default ReplayGain setting (Smart) for a Track on its own:
        // track gain, falling back to album gain.
        FieldCode.FileReplayGain => First(track[FieldCode.ReplayGainTrack], track[FieldCode.ReplayGainAlbum]),
        _ => [],
    };

    /// <summary>
    /// Disc formatted <c>0</c>, <c>-</c>, track formatted <c>00</c>; the track alone without a disc;
    /// <c>#</c> without a track (LT-06 says so for neither; Kitara also shows it for a disc alone).
    /// </summary>
    private static string DiscAndTrackNo(FieldValues track)
    {
        var trackNo = Number(track[FieldCode.TrackNo], TrackFormat);
        if (trackNo is null) return "#";
        var disc = Number(track[FieldCode.DiscNo], DiscFormat);
        return disc is null ? trackNo : disc + DiscTrackSeparator + trackNo;
    }

    /// <summary>
    /// The title; with ShowMovement on and a Work, <c>Work: II. Movement</c> (movement number in
    /// Roman numerals, LT-12), leaving out the number or the name when it is missing.
    /// </summary>
    private static string? DisplayTitle(FieldValues track)
    {
        var title = track[FieldCode.Title].Text;
        var work = track[FieldCode.Work].Text;
        if (track[FieldCode.ShowMovement].Boolean != true || work is null) return title;
        var number = track[FieldCode.MovementNo].Number is { } no && no >= 1 && no < 4000 ? Roman((int)no) : null;
        var movement = Joined(number, ". ", track[FieldCode.MovementName].Text);
        return movement is null ? title ?? work : $"{work}: {movement}";
    }

    private static string Roman(int number)
    {
        ReadOnlySpan<int> values = [1000, 900, 500, 400, 100, 90, 50, 40, 10, 9, 5, 4, 1];
        string[] symbols = ["M", "CM", "D", "CD", "C", "XC", "L", "XL", "X", "IX", "V", "IV", "I"];
        var text = new System.Text.StringBuilder();
        for (var i = 0; i < values.Length; i++)
        {
            for (; number >= values[i]; number -= values[i]) text.Append(symbols[i]);
        }

        return text.ToString();
    }

    private static int? YearOf(FieldValues track) => track[FieldCode.Year].Date?.Year;

    private static string? Texts(FieldValues track, FieldCode code)
    {
        var list = track.GetList(code);
        return list.Count == 0 ? null : string.Join(ListJoin, list.Select(value => value.Text));
    }

    private static string? Number(FieldValue value, string format) => value.Number?.ToString(format, CultureInfo.InvariantCulture);

    /// <summary>Both parts with the separator between them; either part alone; null when both are missing.</summary>
    private static string? Joined(string? first, string separator, string? second) =>
        (first, second) switch
        {
            (null, _) => second,
            (_, null) => first,
            _ => first + separator + second,
        };

    private static FieldValue[] Text(string? text) => text is null ? [] : [FieldValue.FromString(text)];

    private static FieldValue[] First(FieldValue first, FieldValue second) =>
        !first.IsEmpty ? [first] : !second.IsEmpty ? [second] : [];
}
