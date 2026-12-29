using Kitara.Audio;
using Kitara.Fields;
using Kitara.Library;

namespace Kitara.Playback;

/// <summary>Which <b>Tracks</b> overlap when one follows the other by itself, and which join without a gap instead.</summary>
internal static class CrossfadeRules
{
    /// <summary>The <b>Fields</b> that <see cref="Allow"/> needs.</summary>
    public static IReadOnlyList<FieldCode> Fields { get; } =
        [.. Album.Fields, FieldCode.DiscNo, FieldCode.TrackNo, FieldCode.DisableCrossfade, FieldCode.FileDuration];

    /// <summary>
    /// Whether a Track is long enough for a crossfade at one of its ends: for the period and the time to prepare the one after it.
    /// One that began in a crossfade and is shorter than two periods passes too, though the one after it can only be prepared once
    /// the one before is silent, which is after their overlap should begin. They then overlap for what is left of the period, which
    /// sounds better than no crossfade.
    /// </summary>
    public static bool IsLongEnough(TimeSpan length, CrossfadeSettings settings) => length >= settings.Period + NowPlaying.JoinLead;

    /// <summary>Whether <paramref name="next"/> may begin while <paramref name="playing"/> still plays.</summary>
    public static bool Allow(CrossfadeSettings settings, FieldValues playing, FieldValues next)
    {
        if (IsMarked(playing) || IsMarked(next)) return false;
        if (next[FieldCode.FileDuration].Time is { } length && length > TimeSpan.Zero && !IsLongEnough(length, settings)) return false;
        return !settings.ExceptAlbums || !ContinuesAlbum(playing, next);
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
