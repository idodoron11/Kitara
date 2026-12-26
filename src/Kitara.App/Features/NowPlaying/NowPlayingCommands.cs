using System.Windows.Input;
using Kitara.App.Commands;
using Kitara.App.Controls.TrackList;
using Kitara.App.Features.PlayerBar;
using Kitara.Playback;

namespace Kitara.App.Features.NowPlaying;

/// <summary>
/// The <b>Commands</b> over the <b>Now Playing list</b>: queueing what the track list has selected, moving
/// through it, Repeat and Stop After Current, and the media keys, which work while a Kitara window has focus.
/// </summary>
public static class NowPlayingCommands
{
    private const string Repeat = "GeneralToggleRepeatMode";
    private const string StopAfterCurrent = "PlaybackStopAfterCurrent";

    /// <summary>Registers the handlers; each acts on the view model <paramref name="viewModel"/> gives when it runs, if any.</summary>
    /// <param name="selection">The <b>Tracks</b> selected in the track list now.</param>
    public static void Register(CommandDispatcher commands, Func<MainWindowViewModel?> viewModel, Func<SelectedTracks> selection)
    {
        ArgumentNullException.ThrowIfNull(commands);
        ArgumentNullException.ThrowIfNull(viewModel);

        commands.Register("PlaybackPreviousTrack", () => Run(viewModel()?.PlayerBar.PreviousCommand));
        commands.Register("PlaybackNextAlbum", () => viewModel()?.NowPlaying.NextAlbum());
        commands.Register("PlaybackPreviousAlbum", () => viewModel()?.NowPlaying.PreviousAlbum());
        commands.Register("PlaybackJumpToRandom", () => viewModel()?.TrackList.PlayRandomCommand.ExecuteAsync(null) ?? Task.CompletedTask);
        commands.Register(CommandNames.PlaybackPlayNext, () => WithSelection(viewModel, selection, (nowPlaying, tracks) => nowPlaying.QueueNextAsync(tracks)));
        commands.Register(CommandNames.PlaybackPlayLast, () => WithSelection(viewModel, selection, (nowPlaying, tracks) => nowPlaying.QueueLastAsync(tracks)));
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

    /// <summary>Queue Album Next, which has no <b>Command</b>: queues the album of the first selected <b>Track</b>.</summary>
    public static Task QueueAlbumNextAsync(Func<MainWindowViewModel?> viewModel, Func<SelectedTracks> selection) =>
        WithSelection(viewModel, selection, (nowPlaying, tracks) => nowPlaying.QueueAlbumNextAsync(tracks.First!.Value));

    /// <summary>Runs <paramref name="run"/>, unless nothing is selected.</summary>
    private static Task WithSelection(Func<MainWindowViewModel?> viewModel, Func<SelectedTracks> selection, Func<INowPlaying, SelectedTracks, Task> run) =>
        viewModel()?.NowPlaying is { } nowPlaying && selection() is { FirstRow: >= 0 } tracks ? run(nowPlaying, tracks) : Task.CompletedTask;

    private static void Run(ICommand? command)
    {
        if (command is not null && command.CanExecute(null)) command.Execute(null);
    }
}
