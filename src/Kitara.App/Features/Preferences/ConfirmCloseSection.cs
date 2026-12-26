using Avalonia.Controls;
using Kitara.App.Features.Startup;
using Kitara.App.Localisation;
using Kitara.Settings;

namespace Kitara.App.Features.Preferences;

/// <summary>General: whether closing Kitara asks first while a <b>Track</b> plays.</summary>
public sealed class ConfirmCloseSection() : PreferencesSection(PreferencesTab.General)
{
    public override Control Build(PreferencesEdit edit) =>
        Check(edit, StartAndCloseSettings.ConfirmCloseWhilePlaying, Strings.ConfirmCloseWhilePlaying, "ConfirmCloseWhilePlaying");
}
