using Avalonia.Platform;

namespace Kitara.App.Theme;

/// <summary>
/// The OS's light or dark setting as the windowing platform reports it: the Windows app mode, the
/// macOS appearance, and the freedesktop colour-scheme setting on Linux. With no platform settings
/// (a platform that reports none), the OS reads as light and never changes.
/// </summary>
internal sealed class PlatformSystemTheme : ISystemTheme
{
    private readonly IPlatformSettings? _platform;

    public PlatformSystemTheme(IPlatformSettings? platform)
    {
        _platform = platform;
        if (_platform is not null) _platform.ColorValuesChanged += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
    }

    public bool IsDark => _platform?.GetColorValues().ThemeVariant == PlatformThemeVariant.Dark;

    public event EventHandler? Changed;
}
