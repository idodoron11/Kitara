using Avalonia.Controls;
using Kitara.App.Features.Messages;
using Kitara.App.Features.Startup;
using Kitara.App.Localisation;
using Kitara.Platform;
using Kitara.Playback;

namespace Kitara.App;

// The question before Kitara closes while an Entry plays.
public sealed partial class MainWindow
{
    private bool _askingToClose;
    private bool _closeConfirmed;

    /// <summary>
    /// When the user closes Kitara while an <b>Entry</b> plays and chose to be asked, keeps the window
    /// open and asks; Yes then closes it the same way. A restart, and the end of the OS session, close
    /// it at once, also while the question is open.
    /// </summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnClosing(e);
        if (e.Cancel || _closeConfirmed || !IsByUser(e) || !AsksBeforeClosing()) return;
        e.Cancel = true;
        if (!_askingToClose) _ = AskToCloseAsync(isExit: e.CloseReason == WindowCloseReason.ApplicationShutdown);
    }

    private bool AsksBeforeClosing() =>
        _settings?.Get(StartAndCloseSettings.ConfirmCloseWhilePlaying) == true
        && ViewModel?.NowPlaying.Current.State == PlayerState.Playing;

    /// <summary>
    /// Whether the user closes the window or exits Kitara. An exit that Kitara did not start itself is
    /// the user's only on macOS (Quit in the Dock): on Windows, signing out reports one, not an OS shutdown.
    /// </summary>
    private bool IsByUser(WindowClosingEventArgs e) => e.CloseReason switch
    {
        WindowCloseReason.WindowClosing => true,
        WindowCloseReason.ApplicationShutdown => !ApplicationExit.IsRestarting && (e.IsProgrammatic || _hostOs == HostOs.MacOS),
        _ => false,
    };

    private async Task AskToCloseAsync(bool isExit)
    {
        _askingToClose = true;
        try
        {
            if (WindowState == WindowState.Minimized) WindowState = _stateBeforeMinimise; // it would hide the question
            if (await MessageDialog.AskYesNoAsync(this, Strings.CloseKitaraQuestion) != MessageAnswer.Yes) return;
        }
        finally
        {
            _askingToClose = false;
        }

        _closeConfirmed = true;
        try
        {
            if (isExit) ApplicationExit.Exit();
            else Close();
        }
        finally
        {
            _closeConfirmed = false; // a dialog may have kept Kitara open
        }
    }
}
