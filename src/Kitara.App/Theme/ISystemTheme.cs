namespace Kitara.App.Theme;

/// <summary>The OS's light or dark setting, which Follow system follows.</summary>
public interface ISystemTheme
{
    /// <summary>Whether the OS is in dark mode now.</summary>
    bool IsDark { get; }

    /// <summary>Raised when the OS switches between light and dark.</summary>
    event EventHandler? Changed;
}
