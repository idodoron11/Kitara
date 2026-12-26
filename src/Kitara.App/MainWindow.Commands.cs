using Avalonia.Controls;
using CommunityToolkit.Mvvm.Input;
using Kitara.App.Commands;
using Kitara.App.Features.Messages;
using Kitara.App.Features.NowPlaying;
using Kitara.App.Features.Preferences;
using Kitara.App.Frame;
using Kitara.App.Localisation;

namespace Kitara.App;

// The window's Commands: their handlers, the Preferences dialog, and the Hotkeys in effect.
public sealed partial class MainWindow
{
    private WindowState _stateBeforeMinimise = WindowState.Normal;

    /// <summary>
    /// Runs the <b>Commands</b> from this window's menu, its <b>Hotkeys</b> and tests; the window
    /// registers its handlers here. The composition root builds the macOS application menu from it.
    /// </summary>
    public CommandDispatcher Commands { get; } = new();

    /// <summary>
    /// The Preferences dialog that <c>EditPreferences</c> opens over this window. Until one is
    /// given (tests that need no settings), the <b>Command</b> has no handler and stays hidden.
    /// </summary>
    public PreferencesDialog? Preferences
    {
        get => _preferences;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            _preferences = value;
            Commands.Register(CommandNames.EditPreferences, () => value.ShowAsync(this));
            ShowMacMenu();
        }
    }

    private readonly PreferencesDialog? _preferences;

    /// <summary>The window's <b>Command</b> handlers and menu-only actions; a <b>Command</b> without one stays hidden.</summary>
    private void RegisterCommands()
    {
        Commands.Register("FileOpenUrl", OpenFileAsync);
        Commands.Register(CommandNames.FileScanNewMedia, ScanFolderAsync);
        Commands.Register("GeneralExitApplication", () => ApplicationExit.Exit());
        Commands.Register("GeneralRestart", () => ApplicationExit.Restart());
        Commands.Register("EditSelectAll", TrackList.SelectAll);
        Commands.Register(CommandNames.PlaybackPlayPause, () => Run(ViewModel?.PlayerBar.PlayPauseCommand));
        Commands.Register("PlaybackStop", () => Run(ViewModel?.PlayerBar.StopCommand));
        Commands.Register("PlaybackNextTrack", () => Run(ViewModel?.PlayerBar.NextCommand));
        foreach (var (name, seconds) in new[]
        {
            ("PlaybackSkipBack", -5), ("PlaybackSkipForward", 5),
            ("PlaybackMediumSkipBack", -20), ("PlaybackMediumSkipForward", 20),
            ("PlaybackLargeSkipBack", -60), ("PlaybackLargeSkipForward", 60),
        })
        {
            Commands.Register(name, () => ViewModel?.PlayerBar.Skip(TimeSpan.FromSeconds(seconds)));
        }
        var playActions = new PlayActions(() => ViewModel, () => Settings, () => TrackList.SelectedTracks, AskAboutDuplicatesAsync);
        NowPlayingCommands.Register(Commands, () => ViewModel, playActions);
        TrackList.ActivateCommand = new AsyncRelayCommand(async () =>
        {
            // A stored action whose Command does not work yet plays now.
            if (!await Commands.RunAsync(playActions.DoubleClickCommand())) await playActions.PlayNowAsync();
        });
        Commands.Register("ViewApplicationMinimise", ToggleMinimised);
        Commands.Register("ViewToggleShowHeaderBar", () => SetHeaderBarShown(!_headerBarShown));
        // A separator between header-bar buttons: offered in the button editor, it runs nothing.
        Commands.Register(HeaderButton.Separator, () => { });
        _menuActions[MainMenu.AddFilesToLibrary] = AddFilesAsync;
        _menuActions[TrackListMenu.QueueAlbumNext] = playActions.QueueAlbumNextAsync;

        static void Run(System.Windows.Input.ICommand? command)
        {
            if (command is not null && command.CanExecute(null)) command.Execute(null);
        }
    }

    /// <summary>Asks whether to add <b>Tracks</b> that are already in the <b>Now Playing list</b>; null when closed unanswered.</summary>
    private async Task<DuplicateAnswer?> AskAboutDuplicatesAsync(string question, string names)
    {
        var (answer, doNotAskAgain) = await MessageDialog.AskYesNoAsync(this, question, names, Strings.DoNotAskAgain);
        return answer == MessageAnswer.Cancel ? null : new DuplicateAnswer(AddAll: answer == MessageAnswer.Yes, Remember: doNotAskAgain);
    }

    private void ToggleMinimised()
    {
        if (WindowState == WindowState.Minimized)
        {
            WindowState = _stateBeforeMinimise;
        }
        else
        {
            _stateBeforeMinimise = WindowState;
            WindowState = WindowState.Minimized;
        }
    }

    /// <summary>The <b>Hotkeys</b> in effect now.</summary>
    private IReadOnlyList<HotkeyBinding> Hotkeys() =>
        Settings is { } settings ? HotkeySettings.InEffect(HostOs, settings) : DefaultHotkeys.For(HostOs);
}
