using System.Windows.Input;
using Kitara.App.Commands;

namespace Kitara.App.Features.NowPlaying;

/// <summary>
/// The <b>Commands</b> over the <b>Now Playing list</b>: playing and queueing what the track list has selected, moving
/// through it, and the media keys, which work while a Kitara window has focus.
/// </summary>
public static class NowPlayingCommands
{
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
        commands.Register("MultiMediaPrevious", () => Run(viewModel()?.PlayerBar.PreviousCommand));
        commands.Register("MultiMediaPlayPause", () => Run(viewModel()?.PlayerBar.PlayPauseCommand));
        commands.Register("MultiMediaNext", () => Run(viewModel()?.PlayerBar.NextCommand));
        commands.Register("MultiMediaStop", () => Run(viewModel()?.PlayerBar.StopCommand));
    }

    private static void Run(ICommand? command)
    {
        if (command is not null && command.CanExecute(null)) command.Execute(null);
    }
}
