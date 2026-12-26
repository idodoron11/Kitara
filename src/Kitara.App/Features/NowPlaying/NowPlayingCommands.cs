using System.Windows.Input;
using Kitara.App.Commands;
using Kitara.App.Features.PlayerBar;
using Kitara.Playback;

namespace Kitara.App.Features.NowPlaying;

/// <summary>
/// The <b>Commands</b> over the <b>Now Playing list</b>: playing and queueing what the track list has selected, moving
/// through it, Repeat and Stop After Current, and the media keys, which work while a Kitara window has focus.
/// </summary>
public static class NowPlayingCommands
{
    private const string Repeat = "GeneralToggleRepeatMode";
    private const string StopAfterCurrent = "PlaybackStopAfterCurrent";

    /// <summary>Registers the handlers; each acts on the view model <paramref name="viewModel"/> gives when it runs, if any.</summary>
    /// <param name="playActions">What plays and queues the track list's selection.</param>
    public static void Register(CommandDispatcher commands, Func<MainWindowViewModel?> viewModel, PlayActions playActions)
    {
        ArgumentNullException.ThrowIfNull(commands);
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(playActions);

        commands.Register("PlaybackPreviousTrack", () => Run(viewModel()?.PlayerBar.PreviousCommand));
        commands.Register("PlaybackNextAlbum", () => viewModel()?.NowPlaying.NextAlbum());
        commands.Register("PlaybackPreviousAlbum", () => viewModel()?.NowPlaying.PreviousAlbum());
        commands.Register("PlaybackJumpToRandom", () => viewModel()?.TrackList.PlayRandomCommand.ExecuteAsync(null) ?? Task.CompletedTask);
        // Registering PlaybackPlayAllInPanelShuffled here also puts Play Shuffled in the track list's menu and among the double-click choices.
        commands.Register(CommandNames.PlaybackPlayNow, playActions.PlayNowAsync);
        commands.Register(CommandNames.PlaybackPlayAlbumNow, playActions.PlayAlbumNowAsync);
        commands.Register(CommandNames.PlaybackPlayNext, playActions.QueueNextAsync);
        commands.Register(CommandNames.PlaybackPlayLast, playActions.QueueLastAsync);
        commands.RegisterToggle(StopAfterCurrent, () => viewModel()?.NowPlaying.ToggleStopAfterCurrent(), () => viewModel()?.PlayerBar.IsStopAfterSet == true);
        commands.RegisterToggle(Repeat, () => Run(viewModel()?.PlayerBar.CycleRepeatCommand), () => viewModel()?.PlayerBar.Repeat is RepeatMode.All or RepeatMode.One);
        commands.Register("MultiMediaPrevious", () => Run(viewModel()?.PlayerBar.PreviousCommand));
        commands.Register("MultiMediaPlayPause", () => Run(viewModel()?.PlayerBar.PlayPauseCommand));
        commands.Register("MultiMediaNext", () => Run(viewModel()?.PlayerBar.NextCommand));
        commands.Register("MultiMediaStop", () => Run(viewModel()?.PlayerBar.StopCommand));
    }

    /// <summary>The toggle whose state the player bar's property <paramref name="property"/> is; null when it is none's.</summary>
    public static string? ToggleShownBy(string? property) => property switch
    {
        nameof(PlayerBarViewModel.Repeat) => Repeat,
        nameof(PlayerBarViewModel.IsStopAfterSet) => StopAfterCurrent,
        _ => null,
    };

    private static void Run(ICommand? command)
    {
        if (command is not null && command.CanExecute(null)) command.Execute(null);
    }
}
