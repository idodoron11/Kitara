using Kitara.App.Features.Preferences;
using Kitara.Settings;

namespace Kitara.App.Theme;

/// <summary>Kitara's built-in <b>Themes</b>.</summary>
public enum BuiltInTheme
{
    KitaraLight,
    KitaraDark,
}

/// <summary>The rule that picks the active <b>Theme</b>.</summary>
public enum ThemeMode
{
    /// <summary>Always Kitara Light.</summary>
    KitaraLight,

    /// <summary>Always Kitara Dark.</summary>
    KitaraDark,

    /// <summary>Kitara Dark while the OS is in dark mode, else Kitara Light.</summary>
    FollowSystem,
}

/// <summary>The <b>Preferences</b> that decide how Kitara looks.</summary>
public static class ThemeSettings
{
    /// <summary>The <b>Theme mode</b>, on Layout (1). <b>Default</b>: Kitara Light, as the reference build's default skin is light.</summary>
    public static readonly Setting<ThemeMode> Mode =
        Setting.Preference("layout.theme.mode", ThemeMode.KitaraLight, PreferencesJson.Default.ThemeMode, PreferencesTab.Layout1);
}
