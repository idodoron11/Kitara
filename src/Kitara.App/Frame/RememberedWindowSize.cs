using Avalonia.Controls;
using Kitara.Settings;

namespace Kitara.App.Frame;

/// <summary>
/// Keeps a window's size as <b>UI state</b>: the window opens at the size it had when it was last
/// closed, or at the setting's <b>Default</b>. A maximised, minimised or full-screen window keeps the
/// size it had before.
/// </summary>
public static class RememberedWindowSize
{
    /// <summary>Sizes <paramref name="window"/> from <paramref name="setting"/> now, and saves its size there when it closes. Call before it is shown.</summary>
    public static void Attach(Window window, ISettingsStore settings, Setting<WindowSize> setting)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(setting);
        var size = settings.Get(setting);
        window.Width = size.Width;
        window.Height = size.Height;
        window.Closing += (_, e) =>
        {
            if (e.Cancel || window.WindowState != WindowState.Normal) return;
            settings.Set(setting, new WindowSize(window.ClientSize.Width, window.ClientSize.Height));
        };
    }
}
