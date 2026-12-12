using Avalonia;

namespace Kitara.App.Frame;

/// <summary>Platform options the app builder applies.</summary>
public static class KitaraPlatformOptions
{
    /// <summary>
    /// Linux keeps the window manager's decorations: Avalonia's experimental X11 drawn decorations
    /// stay off, so the window buttons follow the window manager. Avalonia 12.2 has no Wayland
    /// backend in Avalonia.Desktop, so Kitara runs on X11 or XWayland.
    /// </summary>
    // Both properties are Avalonia's experimental API (diagnostics AVALONIA_X11_CSD and
    // AVALONIA_X11_FORCE_CSD); they are named here only to state that they stay off.
#pragma warning disable AVALONIA_X11_CSD, AVALONIA_X11_FORCE_CSD
    public static X11PlatformOptions X11 => new() { EnableDrawnDecorations = false, ForceDrawnDecorations = false };
#pragma warning restore AVALONIA_X11_CSD, AVALONIA_X11_FORCE_CSD

    /// <summary>The environment variables that would turn the X11 drawn decorations on.</summary>
    public static IReadOnlyList<string> X11DrawnDecorationVariables { get; } = ["AVALONIA_X11_CSD", "AVALONIA_X11_FORCE_CSD"];
}
