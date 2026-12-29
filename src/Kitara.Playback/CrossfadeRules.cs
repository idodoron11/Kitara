using Kitara.Audio;
using Kitara.Fields;
using Kitara.Library;

namespace Kitara.Playback;

/// <summary>Which <b>Tracks</b> overlap when one follows the other, and which join without a gap instead, or start once the other is silent.</summary>
internal static class CrossfadeRules
{
    /// <summary>The <b>Fields</b> that <see cref="Allow"/> and <see cref="AllowSkip"/> need.</summary>
    public static IReadOnlyList<FieldCode> Fields { get; } =
        [.. Album.Fields, FieldCode.DiscNo, FieldCode.TrackNo, FieldCode.DisableCrossfade, FieldCode.FileDuration];

    /// <summary>
    /// Whether a Track is long enough for a crossfade at one of its ends: for the period and the time to prepare the one after it.
    /// One that began in a crossfade and is shorter than two periods passes too, though the one after it can only be prepared once
    /// the one before is silent, which is after their overlap should begin. They then overlap for what is left of the period, which
    /// sounds better than no crossfade.
    /// </summary>
    public static bool IsLongEnough(TimeSpan length, CrossfadeSettings settings) => length >= settings.Period + NowPlaying.JoinLead;

    /// <summary>Whether <paramref name="next"/>, which follows by itself, may begin while <paramref name="playing"/> still plays.</summary>
    public static bool Allow(CrossfadeSettings settings, FieldValues playing, FieldValues next) =>
        AllowSkip(settings, playing, next) && !(settings.ExceptAlbums && ContinuesAlbum(playing, next));

    /// <summary>
    /// Whether <paramref name="next"/> may begin while <paramref name="playing"/> still plays when the user starts it. Also the next track of the
    /// same album may: the exception for albums keeps them running on as they were made, and a skip breaks that off anyway. How much of the playing one is left doesn't matter: the overlap is as short as that.
    /// </summary>
    public static bool AllowSkip(CrossfadeSettings settings, FieldValues playing, FieldValues next)
    {
        if (IsMarked(playing) || IsMarked(next)) return false;
        return next[FieldCode.FileDuration].Time is not { } length || length <= TimeSpan.Zero || IsLongEnough(length, settings);
    }

    private static bool IsMarked(FieldValues track) => track[FieldCode.DisableCrossfade].Boolean == true;

    /// <summary>The next track of the same album: by its number on the same disc, or the first of the next disc.</summary>
    private static bool ContinuesAlbum(FieldValues playing, FieldValues next)
    {
        if (Album.Of(playing) is not { } album || album != Album.Of(next)) return false;
        if (next[FieldCode.TrackNo].Number is not { } number) return false;
        var (disc, nextDisc) = (DiscOf(playing), DiscOf(next));
        return nextDisc == disc ? number == playing[FieldCode.TrackNo].Number + 1 : nextDisc == disc + 1 && number == 1;
    }

    private static double DiscOf(FieldValues track) => track[FieldCode.DiscNo].Number ?? 1;
}
