using Avalonia.Controls;
using Kitara.App.Localisation;
using Kitara.App.Theme;
using Kitara.Settings;

namespace Kitara.App.Features.Preferences;

/// <summary>Layout (1): the <b>Theme mode</b>, picked from Kitara Light, Kitara Dark and Follow system. A change applies at once.</summary>
public sealed class ThemeModeSection() : PreferencesSection(PreferencesTab.Layout1)
{
    /// <summary>The modes in the picker's order.</summary>
    private static readonly ThemeMode[] Choices = [ThemeMode.KitaraLight, ThemeMode.KitaraDark, ThemeMode.FollowSystem];

    /// <summary>A mode's name in the current UI language.</summary>
    private static string NameOf(ThemeMode mode) => mode switch
    {
        ThemeMode.KitaraDark => Strings.ThemeKitaraDark,
        ThemeMode.FollowSystem => Strings.ThemeModeFollowSystem,
        _ => Strings.ThemeKitaraLight,
    };

    public override Control Build(PreferencesEdit edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        var picker = Picker(edit, ThemeSettings.Mode, Choices, NameOf, edit.Get(ThemeSettings.Mode), "ThemeModePicker", minWidth: 200);
        return LabelledRow(Strings.ThemeModeLabel, picker);
    }
}
