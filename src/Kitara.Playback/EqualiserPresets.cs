using Kitara.Audio;

namespace Kitara.Playback;

/// <summary>An <b>Equaliser preset</b>: a curve with a name.</summary>
public sealed record EqualiserPreset(string Name, EqualiserCurve Curve);

/// <summary>The <b>Equaliser presets</b> that come with Kitara, in the order of their names. They cannot be changed; <see cref="EqualiserPresetStore"/> has the user's own too.</summary>
public static class EqualiserPresets
{
    /// <summary>The preset with exactly this name, or null. The letters count, not how Unicode writes them: a tag can do that in another way.</summary>
    public static EqualiserPreset? Find(this IReadOnlyList<EqualiserPreset> presets, string name)
    {
        var tidy = EqualiserPresetName.Tidy(name);
        return presets.FirstOrDefault(preset => preset.Name == tidy);
    }

    public static IReadOnlyList<EqualiserPreset> BuiltIn { get; } =
    [
        // The pre-amplifier, then the bands from 31.25 Hz to 16 kHz, in dB.
        Of("Acoustic", 0, 4.8, 4.5, 3.5, 0.4, 1.8, 1.6, 3.3, 3.8, 3.3, 1.3),
        Of("Bass Booster", -6, 5, 4, 3, 2.1, 1.1, -0.4, -0.4, -0.4, -0.4, -0.4),
        Of("Bass Reducer", 0, -6.2, -4.5, -3.8, -3, -1.6, -0.4, -0.4, -0.4, -0.4, -0.4),
        Of("Classical", 0, 0, 0, 0, 0, 0, 0, 0, -1.5, -3.7, -5.3),
        Of("Club", 0, 0.1, 0.1, 2.3, 3.5, 3.5, 3.5, 2.6, 0.1, 0.1, 0.2),
        Of("Dance", 0, 6.8, 5.3, 4, 2, 0, 0, 0, -3.1, -3.1, 0),
        Of("Deep", 0, 4.5, 3, 1.3, 0.4, 2.3, 1.8, 1.1, -2.8, -4, -5),
        Of("Electronic", 0, 4, 3.5, 0.9, -0.6, -2.6, 1.8, 0.4, 0.9, 3.5, 4.3),
        Of("Hip-Hop", 0, 4.5, 3.8, 0.9, 2.3, -1.3, -1.3, 1.1, -1.3, 1.8, 2.3),
        Of("Jazz", 0, 3.8, 2.3, 0.9, 1.8, -1.8, -1.8, -0.6, 1.1, 2.6, 3.5),
        Of("Latin", 0, 4, 2.3, -0.6, -0.6, -1.8, -1.8, -1.8, -0.4, 2.6, 4),
        Of("Live", 0, -4.6, -2.9, -0.4, 1.8, 3.1, 3.7, 3.7, 2.6, 1.3, 0.4),
        Of("Loudness", 0, 5.2, 3.5, -0.6, -0.6, -2.6, -0.4, -1.6, -5.5, 4.5, 0.4),
        Of("Lounge", 0, -3.5, -1.8, -1.1, 0.9, 3.5, 1.8, -0.4, -1.8, 1.8, 0.4),
        Of("Metal", 0, -0.3, 2.9, 2.7, -0.7, -2.7, -3.1, 0, 3.1, 5.7, 2.9),
        Of("Piano", 0, 2.6, 1.6, -0.6, 2.1, 2.6, 0.6, 3.3, 4, 2.3, 3),
        Of("Pop", 0, -2.4, -0.9, 1.8, 3.5, 4.6, 3.3, 1.5, 0, -0.9, -1.1),
        Of("Reggae", 0, 0, 0, 0, -1.3, -3.7, -0.7, 2, 3.3, 1.8, 0),
        Of("RnB", 0, 2.1, 6.2, 5.5, 1.1, -2.8, -1.8, 2.1, 2.6, 2.3, 3.5),
        Of("Rock", 0, 5.9, 4.8, 1.5, -1.8, -4.6, -1.1, 2.6, 5.5, 6.6, 7),
        Of("Ska", 0, -1.8, -3, -2.8, -0.4, 2.6, 3.5, 5.5, 6, 6.5, 6),
        Of("Small Speakers", 0, 4.8, 3.5, 3, 1.8, 0.4, -0.6, -1.6, -3, -4, -4.5),
        Of("Soft", 0, 3, 0.9, -0.9, -1.8, -1.1, 2.8, 5.2, 6, 6.5, 7.2),
        Of("Soft Rock", 0, 2.6, 2.6, 1.3, -0.4, -2.8, -3.5, -2.6, -0.4, 1.8, 2.6),
        Of("Spoken Word", 0, -4.3, -1.1, -0.4, 0.1, 3, 4.3, 4.8, 3.8, 1.8, -0.6),
        Of("Techno", 0, 4.8, 3.5, 0.1, -3.5, -3, 0.1, 4.8, 6, 6, 5.7),
        Of("Treble Booster", 0, -0.4, -0.4, -0.4, -0.4, -0.4, 0.6, 2.1, 3.3, 3.8, 5.2),
        Of("Treble Reducer", 0, -0.4, -0.4, -0.4, -0.4, -0.4, -1.6, -3, -4, -4.8, -5.5),
        Of("Vocal Booster", 0, -2.1, -3.3, -3.3, 0.9, 3.3, 3.3, 2.6, 1, -0.3, -2.1),
    ];

    private static EqualiserPreset Of(string name, double preAmp, params ReadOnlySpan<double> gains) => new(name, new EqualiserCurve(preAmp, gains));
}
