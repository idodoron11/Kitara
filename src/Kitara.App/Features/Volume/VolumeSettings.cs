using System.Text.Json.Serialization;
using Kitara.Settings;

namespace Kitara.App.Features.Volume;

/// <summary>The <b>Preferences</b> of the volume.</summary>
public static class VolumeSettings
{
    /// <summary>
    /// The volume, 0 to 1. <b>Default</b>: 1, so nothing is quieter than its file. The player bar and
    /// the volume <b>Commands</b> change it; the Preferences dialog doesn't show it.
    /// </summary>
    public static readonly Setting<double> Level =
        Setting.Preference("player.volume", 1.0, VolumeJson.Default.Double, PreferencesTab.Player);

    /// <summary>Whether the volume follows a logarithmic scale of 40 dB, which makes quiet levels easier to set. <b>Default</b>: no, it is linear.</summary>
    public static readonly Setting<bool> Logarithmic =
        Setting.Preference("player.logarithmicVolume", false, VolumeJson.Default.Boolean, PreferencesTab.Player);

    /// <summary>The volume in effect, within its range also when the settings file was edited by hand.</summary>
    public static double LevelIn(ISettingsStore settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return Math.Clamp(settings.Get(Level), 0, 1);
    }

    /// <summary>The gain that the volume and its scale come to.</summary>
    public static double GainIn(ISettingsStore settings)
    {
        var level = LevelIn(settings);
        return level > 0 && settings.Get(Logarithmic) ? Math.Pow(10, (level - 1) * 2) : level;
    }
}

/// <summary>The source-generated serialisers of these settings (no reflection).</summary>
[JsonSerializable(typeof(double))]
[JsonSerializable(typeof(bool))]
internal sealed partial class VolumeJson : JsonSerializerContext;
