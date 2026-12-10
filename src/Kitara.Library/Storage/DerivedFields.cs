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
/// reads no artist roles, so every artist value has the Artist role; the Performer, Guest and
/// Remixer splits are not computed (empty) until milestone 10 reads roles (LT-10 basic roles).
/// </remarks>
internal static class DerivedFields
{
    /// <summary>The default of <c>TagFormatDiscNo</c>.</summary>
    private const string DiscFormat = "0";

    /// <summary>The default of <c>TagFormatTrackNo</c>.</summary>
    private const string TrackFormat = "00";

    /// <summary>The default of <c>TagFormatDiscAndTrackNoSeparator</c>.</summary>
    private const string DiscTrackSeparator = "-";

    private static readonly FieldCode[] None = [];

    /// <summary>
    /// Every computed field's rule with the stored fields it reads, side by side so the two cannot
    /// drift (a rule reads only the inputs listed with it). A field missing here is not computed yet.
    /// </summary>
    private static readonly Dictionary<FieldCode, Rule> Rules = new()
    {
        // "Artist - Title", the text the player bar shows; either part alone when the other is missing.
        [FieldCode.ArtistAndTitle] = new(
            [FieldCode.Artist, FieldCode.Title],
            track => Text(Joined(Texts(track, FieldCode.Artist), " - ", track[FieldCode.Title].Text))),

        // "01. Title" (Kitara's choice: the track number as DiscAndTrackNo formats it).
        [FieldCode.TrackAndTitle] = new(
            [FieldCode.TrackNo, FieldCode.Title],
            track => Text(Joined(Number(track[FieldCode.TrackNo], TrackFormat), ". ", track[FieldCode.Title].Text))),
        [FieldCode.DiscAndTrackNo] = new([FieldCode.DiscNo, FieldCode.TrackNo], track => Text(DiscAndTrackNo(track))),

        // "Album [Year]", as the field's label reads; "[Year]" alone when there is no album.
        [FieldCode.AlbumAndYear] = new(
            [FieldCode.Album, FieldCode.Year],
            track => Text(Joined(track[FieldCode.Album].Text, " ", YearOf(track) is { } year ? $"[{year}]" : null))),
        [FieldCode.DisplayTitle] = new(
            [FieldCode.Title, FieldCode.ShowMovement, FieldCode.Work, FieldCode.MovementNo, FieldCode.MovementName],
            track => Text(DisplayTitle(track))),
        [FieldCode.YearOnly] = new([FieldCode.Year], track => YearOf(track) is { } year ? [FieldValue.FromNumber(year)] : []),

        // "1990s" (Kitara's choice of text).
        [FieldCode.Decade] = new([FieldCode.Year], track => YearOf(track) is { } year ? Text($"{year / 10 * 10}s") : []),
        [FieldCode.ArtistPeople] = ListOf(FieldCode.Artist),
        [FieldCode.Artists] = ListOf(FieldCode.Artist),
        [FieldCode.ArtistsWithArtistRole] = ListOf(FieldCode.Artist),
        [FieldCode.ComposerPeople] = ListOf(FieldCode.Composer),
        [FieldCode.Composers] = ListOf(FieldCode.Composer),
        [FieldCode.Genres] = ListOf(FieldCode.Genre),
        [FieldCode.GenreSplits] = ListOf(FieldCode.Genre),
        [FieldCode.HasLyrics] = new(
            [FieldCode.Lyrics, FieldCode.SynchronisedLyrics],
            track => [FieldValue.FromBoolean(!track[FieldCode.Lyrics].IsEmpty || !track[FieldCode.SynchronisedLyrics].IsEmpty)]),

        // The gain in effect under the default ReplayGain setting (Smart) for a Track on its own:
        // track gain, falling back to album gain.
        [FieldCode.FileReplayGain] = new(
            [FieldCode.ReplayGainTrack, FieldCode.ReplayGainAlbum],
            track => First(track[FieldCode.ReplayGainTrack], track[FieldCode.ReplayGainAlbum])),
    };

    /// <summary>The stored fields <paramref name="code"/> is computed from; none for a field not computed yet.</summary>
    public static IReadOnlyList<FieldCode> Inputs(FieldCode code) => Rules.TryGetValue(code, out var rule) ? rule.Inputs : None;

    /// <summary>
    /// The value of <paramref name="code"/> for a Track holding <paramref name="track"/> (at least
    /// the field's <see cref="Inputs"/>): a list for the people and genre splits, one value for the
    /// others, nothing when the field is empty or not computed yet.
    /// </summary>
    public static IReadOnlyList<FieldValue> Compute(FieldCode code, FieldValues track) =>
        Rules.TryGetValue(code, out var rule) ? rule.Compute(track) : [];

    /// <summary>A split: every value of the one stored <paramref name="input"/>.</summary>
    private static Rule ListOf(FieldCode input) => new([input], track => track.GetList(input));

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

    /// <summary>A Multi-value field's values in composed text, as views show a list.</summary>
    private static string? Texts(FieldValues track, FieldCode code) => ListValues.Display(track.GetList(code).Select(value => value.Text));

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

    /// <summary>A Derived field's stored inputs and the rule computing it from them.</summary>
    private sealed record Rule(FieldCode[] Inputs, Func<FieldValues, IReadOnlyList<FieldValue>> Compute);
}
