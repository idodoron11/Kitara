using Kitara.App.Commands;
using Kitara.App.Controls.TrackList;
using Kitara.Playback;

namespace Kitara.App.Features.NowPlaying;

/// <summary>
/// The <b>Commands</b> that fill the <b>Now Playing list</b> from the track list's selection.
/// UI-thread-only.
/// </summary>
/// <param name="nowPlaying">What they act on; null while the window shows nothing, when they do nothing.</param>
/// <param name="selection">The Tracks selected in the track list now.</param>
public sealed class NowPlayingCommands(Func<INowPlaying?> nowPlaying, Func<SelectedTracks> selection)
{
    /// <summary>Registers their handlers.</summary>
    public void Register(CommandDispatcher commands)
    {
        ArgumentNullException.ThrowIfNull(commands);
        commands.Register(CommandNames.PlaybackPlayNext, () => WithSelection((playing, tracks) => playing.QueueNextAsync(tracks)));
        commands.Register(CommandNames.PlaybackPlayLast, () => WithSelection((playing, tracks) => playing.QueueLastAsync(tracks)));
    }

    /// <summary>Queues the album of the first selected <b>Track</b> (Queue Album Next, which has no <b>Command</b>).</summary>
    public Task QueueAlbumNextAsync() => WithSelection((playing, tracks) => playing.QueueAlbumNextAsync(tracks.First!.Value));

    /// <summary>Runs <paramref name="run"/> unless nothing is selected.</summary>
    private Task WithSelection(Func<INowPlaying, SelectedTracks, Task> run) =>
        nowPlaying() is { } playing && selection() is { FirstRow: >= 0 } tracks ? run(playing, tracks) : Task.CompletedTask;
}
