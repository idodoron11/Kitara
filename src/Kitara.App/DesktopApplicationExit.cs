using Avalonia.Controls.ApplicationLifetimes;
using Kitara.Platform;

namespace Kitara.App;

/// <summary>
/// Exiting the desktop application: the lifetime closes every window (each stores its UI state)
/// and raises its exit, where the settings are saved and every module disposed. A restart then
/// starts Kitara again; <see cref="StartAgainIfRestarting"/> must run after everything else on exit,
/// so the new Kitara finds the <b>Library</b> free.
/// </summary>
public sealed class DesktopApplicationExit(IClassicDesktopStyleApplicationLifetime desktop) : IApplicationExit
{
    public bool IsRestarting { get; private set; }

    public void Exit() => desktop.TryShutdown();

    public void Restart()
    {
        IsRestarting = true;
        if (!desktop.TryShutdown()) IsRestarting = false; // a window refused to close
    }

    /// <summary>Starts Kitara again when a restart was asked for.</summary>
    public void StartAgainIfRestarting()
    {
        if (IsRestarting) Relaunch.StartAgain();
    }
}
