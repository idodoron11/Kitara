using Avalonia.Controls;
using Avalonia.Media;
using Kitara.App.Features.NowPlaying;
using Kitara.App.Features.Volume;
using Kitara.App.Localisation;
using Kitara.Settings;

namespace Kitara.App.Features.Preferences;

/// <summary>Player: what Kitara does to the sound. A change applies at once.</summary>
public sealed class SoundEffectsSection() : PreferencesSection(PreferencesTab.Player)
{
    public override Control Build(PreferencesEdit edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        return new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = Strings.SoundEffectsHeader, FontWeight = FontWeight.SemiBold },
                Check(edit, NowPlayingSettings.SmoothFades, Strings.SmoothFades, "SmoothFades"),
                Check(edit, VolumeSettings.Logarithmic, Strings.LogarithmicVolume, "LogarithmicVolume"),
            },
        };
    }
}
