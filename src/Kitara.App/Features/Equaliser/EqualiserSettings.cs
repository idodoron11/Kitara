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

    /// <summary>The name of the chosen <b>Equaliser preset</b>; none is the manual curve, which is flat. <b>Default</b>: none.</summary>
    public static readonly Setting<string?> Preset =
        Setting.Preference("player.equaliser.preset", (string?)null, EqualiserJson.Default.String, PreferencesTab.Player);

    /// <summary>The chosen curve, whether the equaliser is on or not; flat when no preset has the name in the settings.</summary>
    public static EqualiserCurve ChosenIn(ISettingsStore settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return (settings.Get(Preset) is { } name ? EqualiserPresets.Find(name)?.Curve : null) ?? EqualiserCurve.Flat;
    }

    /// <summary>The curve to be heard, or null while the equaliser is off.</summary>
    public static EqualiserCurve? HeardIn(ISettingsStore settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.Get(IsOn) ? ChosenIn(settings) : null;
    }
}

/// <summary>The source-generated serialisers of these settings (no reflection).</summary>
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(string))]
internal sealed partial class EqualiserJson : JsonSerializerContext;
