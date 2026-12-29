using Kitara.Audio;
using Kitara.Fields;

namespace Kitara.Playback;

/// <summary>What the user chose for the equaliser, and so which curve each <b>Track</b> has.</summary>
/// <param name="Curve">The curve for every Track without a preset of its own; null for the preset named like the Track's genre.</param>
/// <param name="Presets">The <b>Equaliser presets</b> there are.</param>
public sealed record EqualiserChoice(EqualiserCurve? Curve, IReadOnlyList<EqualiserPreset> Presets)
{
    /// <summary>The preset is chosen by genre.</summary>
    public bool IsByGenre => Curve is null;

    /// <summary>
    /// The curve for <paramref name="track"/>: its own preset's, unless the user left that for the curve they chose; else the chosen one, or the
    /// one of its genre. Of several genres, the first that has a preset counts. A name without a preset is a flat curve.
    /// </summary>
    /// <param name="track">Null for none: what is chosen, and flat for a choice by genre.</param>
    public EqualiserCurve CurveFor(TrackEqualiser? track)
    {
        if (UsesOwnPreset(track)) return Find(track!.Preset!) ?? EqualiserCurve.Flat;
        return Curve ?? track?.Genres.Select(Find).FirstOrDefault(curve => curve is not null) ?? EqualiserCurve.Flat;
    }

    /// <summary>Whether <paramref name="track"/> has a preset of its own that decides its curve. It always does when the others' are chosen by genre.</summary>
    public bool UsesOwnPreset(TrackEqualiser? track) => track?.Preset is not null && (IsByGenre || !track.IsPresetLeft);

    /// <summary>Whether there is a preset with this name.</summary>
    public bool Has(string name) => Find(name) is not null;

    // Tidied, as the presets' names are: a tag can write the same letters in another way.
    private EqualiserCurve? Find(string name) => Presets.FirstOrDefault(preset => preset.Name == EqualiserPresetName.Tidy(name))?.Curve;
}

/// <summary>What a <b>Track</b> says about its curve.</summary>
/// <param name="Preset">The name of its own <b>Equaliser preset</b>, also of one that does not exist; null for none.</param>
/// <param name="Genres">Its genres, in order.</param>
/// <param name="IsPresetLeft">The user chose a curve while it played, which it has instead of its own preset until it starts again.</param>
public sealed record TrackEqualiser(string? Preset, IReadOnlyList<string> Genres, bool IsPresetLeft = false)
{
    /// <summary>The <b>Fields</b> that <see cref="Of"/> needs.</summary>
    public static IReadOnlyList<FieldCode> Fields { get; } = [FieldCode.EqualiserName, FieldCode.Genre];

    /// <summary>One that says nothing.</summary>
    public static TrackEqualiser None { get; } = new(null, []);

    public static TrackEqualiser Of(FieldValues track)
    {
        ArgumentNullException.ThrowIfNull(track);
        return new TrackEqualiser(track[FieldCode.EqualiserName].Text, [.. track.GetList(FieldCode.Genre).Select(genre => genre.Text).OfType<string>()]);
    }
}
