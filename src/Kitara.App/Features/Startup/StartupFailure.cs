using Avalonia.Controls;
using Kitara.App.Localisation;
using Kitara.Library;

namespace Kitara.App.Features.Startup;

/// <summary>
/// What Kitara does when its <b>Library</b> cannot be opened at start: a small window with the
/// reason, and an exit when it closes.
/// </summary>
/// <remarks>
/// A second Kitara only says "Kitara is already running" and exits. Handing the
/// files it was started with to the running Kitara is milestone 15's.
/// </remarks>
public static class StartupFailure
{
    /// <summary>The process exit code after a failed start.</summary>
    public const int ExitCode = 1;

    /// <summary>
    /// The message for <paramref name="error"/>: "Kitara is already running" for a Library in use,
    /// else the Library's folder and the reason the OS gave.
    /// </summary>
    public static string Describe(LibraryOpenException error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.Failure == LibraryOpenFailure.InUse
            ? Strings.AlreadyRunning
            : Message.Format(Strings.LibraryNotOpened, ("folder", error.Folder), ("reason", error.InnerException?.Message ?? error.Message));
    }

    /// <summary>
    /// The window that shows <paramref name="error"/>; when it closes (OK or the close button) it
    /// calls <paramref name="requestExit"/> with <see cref="ExitCode"/>, once.
    /// </summary>
    public static Window CreateWindow(LibraryOpenException error, Action<int> requestExit)
    {
        ArgumentNullException.ThrowIfNull(requestExit);
        var window = new StartupMessageWindow { Message = Describe(error) };
        window.Closed += (_, _) => requestExit(ExitCode);
        return window;
    }
}
