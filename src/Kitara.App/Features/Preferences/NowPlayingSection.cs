using Avalonia.Controls;
using Kitara.App.Features.Startup;
using Kitara.App.Localisation;
using Kitara.Settings;

namespace Kitara.App.Features.Preferences;

/// <summary>Now Playing: whether each start begins with an empty <b>Now Playing list</b>. A change applies at the next start.</summary>
public sealed class NowPlayingSection() : PreferencesSection(PreferencesTab.NowPlaying)
{
    public override Control Build(PreferencesEdit edit) =>
        Check(edit, StartAndCloseSettings.ClearListOnRestart, Strings.ClearListOnRestart, "ClearListOnRestart");
}
