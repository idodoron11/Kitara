using System.Text.Json.Serialization;
using Kitara.Audio;
using Kitara.Playback;
using Kitara.Settings;

namespace Kitara.App.Features.Equaliser;

/// <summary>The <b>Preferences</b> of the equaliser. Its window and <b>Commands</b> change them; the Preferences dialog doesn't show them.</summary>
public static class EqualiserSettings
{
    /// <summary>Whether the equaliser acts. <b>Default</b>: no.</summary>
    public static readonly Setting<bool> IsOn =
        Setting.Preference("player.equaliser.on", false, EqualiserJson.Default.Boolean, PreferencesTab.Player);

    /// <summary>The name of the chosen <b>Equaliser preset</b>; none is the manual curve. <b>Default</b>: none.</summary>
    public static readonly Setting<string?> Preset =
        Setting.Preference("player.equaliser.preset", (string?)null, EqualiserJson.Default.String, PreferencesTab.Player);

    /// <summary>Whether each <b>Track</b> gets the preset named like its genre, whatever <see cref="Preset"/> says. <b>Default</b>: no.</summary>
    public static readonly Setting<bool> ByGenre =
        Setting.Preference("player.equaliser.byGenre", false, EqualiserJson.Default.Boolean, PreferencesTab.Player);

    /// <summary>The curve that is no preset, which moving a slider changes. <b>Default</b>: none, which is flat.</summary>
    public static readonly Setting<ManualCurve?> Manual =
        Setting.Preference("player.equaliser.manual", (ManualCurve?)null, EqualiserJson.Default.ManualCurve, PreferencesTab.Player);

    /// <summary>Every setting that <see cref="HeardIn"/> reads.</summary>
    public static readonly IReadOnlyList<Setting> All = [IsOn, Preset, ByGenre, Manual];

    /// <summary>What is chosen, whether the equaliser is on or not; a flat curve when no preset has the name in the settings.</summary>
    public static EqualiserChoice ChosenIn(ISettingsStore settings, EqualiserPresetStore presets)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(presets);
        var all = presets.All;
        if (settings.Get(ByGenre)) return new EqualiserChoice(null, all);
        var chosen = settings.Get(Preset) is { } name ? all.FirstOrDefault(p => p.Name == name)?.Curve : settings.Get(Manual)?.ToCurve();
        return new EqualiserChoice(chosen ?? EqualiserCurve.Flat, all);
    }

    /// <summary>The choice to be heard, or null while the equaliser is off.</summary>
    public static EqualiserChoice? HeardIn(ISettingsStore settings, EqualiserPresetStore presets)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.Get(IsOn) ? ChosenIn(settings, presets) : null;
    }
}

/// <summary>The manual curve as the settings file holds it, in dB.</summary>
public sealed record ManualCurve(double PreAmp, IReadOnlyList<double> Gains)
{
    public static ManualCurve Of(EqualiserCurve curve)
    {
        ArgumentNullException.ThrowIfNull(curve);
        return new ManualCurve(curve.PreAmp, curve.Gains);
    }

    /// <summary>The curve, or null when the file was edited into what is none.</summary>
    public EqualiserCurve? ToCurve() =>
        Gains is not null && EqualiserCurve.IsBandCount(Gains.Count) && Gains.Append(PreAmp).All(gain => Math.Abs(gain) <= EqualiserCurve.HighestGain)
            ? new EqualiserCurve(PreAmp, [.. Gains])
            : null;
}

/// <summary>The source-generated serialisers of these settings (no reflection).</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(ManualCurve))]
[JsonSerializable(typeof(string))]
internal sealed partial class EqualiserJson : JsonSerializerContext;
