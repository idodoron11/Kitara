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
    /// Whether a Track is long enough for a crossfade at one of its ends. The one after it must have time to be prepared: when it
    /// ends in a crossfade before that, and when it began in one after that, because until then the one before it is still heard.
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
