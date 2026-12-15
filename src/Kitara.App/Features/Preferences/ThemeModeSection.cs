using Avalonia.Controls;
using Avalonia.Layout;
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
        var picker = new ComboBox
        {
            Name = "ThemeModePicker",
            ItemsSource = Choices.Select(NameOf).ToList(),
            SelectedIndex = Math.Max(0, Array.IndexOf(Choices, edit.Get(ThemeSettings.Mode))),
            MinWidth = 200,
        };
        picker.SelectionChanged += (_, _) =>
        {
            if (picker.SelectedIndex >= 0) edit.Set(ThemeSettings.Mode, Choices[picker.SelectedIndex]);
        };
        var label = new TextBlock { Text = Strings.ThemeModeLabel, VerticalAlignment = VerticalAlignment.Center };
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { label, picker } };
    }
}
