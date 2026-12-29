using System.ComponentModel;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.Input;
using Kitara.App.Commands;
using Kitara.App.Features.Equaliser;
using Kitara.App.Features.Messages;
using Kitara.App.Features.NowPlaying;
using Kitara.App.Features.PlayerBar;
using Kitara.App.Features.PlayingTracks;
using Kitara.App.Features.Preferences;
using Kitara.App.Features.Volume;
using Kitara.App.Frame;
using Kitara.App.Localisation;
using Kitara.Platform;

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
    /// The Preferences dialog that <c>EditPreferences</c> opens over this window. Null, the default,
    /// means the window has no Preferences dialog: the <b>Command</b> has no handler and stays hidden.
    /// </summary>
    public PreferencesDialog? Preferences
    {
        get => _preferences;
        init
        {
            if (value is null) return;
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
        Commands.Register("EditSelectAll", () =>
        {
            if (PlayingTracks.IsKeyboardFocusWithin) PlayingTracks.SelectAll();
            else TrackList.SelectAll();
        });
        foreach (var (name, seconds) in new[]
        {
            ("PlaybackSkipBack", -5), ("PlaybackSkipForward", 5),
            ("PlaybackMediumSkipBack", -20), ("PlaybackMediumSkipForward", 20),
            ("PlaybackLargeSkipBack", -60), ("PlaybackLargeSkipForward", 60),
        })
        {
            Commands.Register(name, () => ViewModel?.PlayerBar.Skip(TimeSpan.FromSeconds(seconds)));
        }
        var playActions = new PlayActions(() => ViewModel, () => _settings, () => TrackList.SelectedTracks);
        NowPlayingCommands.Register(Commands, () => ViewModel, playActions);
        VolumeCommands.Register(Commands, () => ViewModel?.Volume, PlayerControls.ShowVolume);
        EqualiserCommands.Register(Commands, () => ViewModel?.Equaliser, ShowEqualiser);
        TrackList.ActivateCommand = new AsyncRelayCommand(() => Commands.RunAsync(playActions.DoubleClickCommand()));
        TrackList.UserSelected += (_, _) => ViewModel?.OnUserSelected(() => TrackList.SelectedTracks.First);
        Commands.Register("GeneralGotoNowPlayingTrack", PlayingTracks.ScrollToPlaying);
        Commands.RegisterToggle(
            CommandNames.ViewToggleShowUpcomingTracks, () => ViewModel?.PlayingTracks.ToggleShowsUpcoming(), () => ViewModel?.PlayingTracks.ShowsUpcoming == true);
        RegisterPlayingTracksEditing();
        Commands.Register("ViewApplicationMinimise", ToggleMinimised);
        Commands.Register("ViewToggleShowHeaderBar", () => SetHeaderBarShown(!_headerBarShown));
        // A separator between header-bar buttons: offered in the button editor, it runs nothing.
        Commands.Register(HeaderButton.Separator, () => { });
        _menuActions[MainMenu.AddFilesToLibrary] = AddFilesAsync;
        RegisterShuffleActions();
        _menuActions[MainMenu.Crossfade] = () =>
        {
            ViewModel?.NowPlayingPreferences.ToggleCrossfade();
            return Task.CompletedTask;
        };
        RegisterThemeActions();
        RegisterSnapshotActions();
        // The menus of Windows and Linux are built as they open; the macOS menu bar has to follow.
        Commands.StateChanged += (_, _) =>
        {
            if (_hostOs == HostOs.MacOS) ShowMacMenu();
        };
        _menuActions[TrackListMenu.QueueAlbumNext] = playActions.QueueAlbumNextAsync;
    }

    private PlayerBarViewModel? _followedPlayerBar;
    private PlayingTracksViewModel? _followedPlayingTracks;

    /// <summary>Follows the Playing Tracks <b>Panel</b>'s view model, so the macOS menu bar names the change that Undo takes back.</summary>
    private void FollowLastChange(PlayingTracksViewModel? playingTracks)
    {
        if (_followedPlayingTracks is not null) _followedPlayingTracks.PropertyChanged -= OnPlayingTracksChanged;
        _followedPlayingTracks = playingTracks;
        if (playingTracks is not null) playingTracks.PropertyChanged += OnPlayingTracksChanged;
    }

    private void OnPlayingTracksChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlayingTracksViewModel.LastChangeText) && _hostOs == HostOs.MacOS) ShowMacMenu();
    }

    /// <summary>Follows the player bar's view model, so what shows a toggle's state hears of it however it changed.</summary>
    private void FollowToggles(PlayerBarViewModel? playerBar)
    {
        if (_followedPlayerBar is not null) _followedPlayerBar.PropertyChanged -= OnPlayerBarChanged;
        _followedPlayerBar = playerBar;
        if (playerBar is not null) playerBar.PropertyChanged += OnPlayerBarChanged;
    }

    private void OnPlayerBarChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (NowPlayingCommands.ToggleShownBy(e.PropertyName) is { } command) Commands.NotifyStateChanged(command);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        FollowToggles(ViewModel?.PlayerBar);
        FollowLastChange(ViewModel?.PlayingTracks);
        if (_hostOs == HostOs.MacOS) ShowMacMenu();
    }

    private void ToggleMinimised()
    {
        WindowState = WindowState == WindowState.Minimized ? _stateBeforeMinimise : WindowState.Minimized;
    }

    /// <summary>The <b>Hotkeys</b> in effect now.</summary>
    private IReadOnlyList<HotkeyBinding> Hotkeys() => HotkeySettings.InEffect(HostOs, _settings);
}
