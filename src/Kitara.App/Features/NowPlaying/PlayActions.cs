using Kitara.App.Commands;
using Kitara.App.Controls.TrackList;
using Kitara.Library;
using Kitara.Playback;
using Kitara.Settings;

namespace Kitara.App.Features.NowPlaying;

/// <summary>
/// Plays and queues what the track list has selected, the way the user's <b>Preferences</b> say
/// (<see cref="PlayActionSettings"/>). UI-thread-only.
/// </summary>
/// <param name="viewModel">Gives the main window's view model when an action runs; nothing happens without one.</param>
/// <param name="settings">Gives the settings when an action runs; the <b>Defaults</b> apply without them.</param>
/// <param name="selection">Gives the <b>Tracks</b> selected in the track list.</param>
public sealed class PlayActions(
    Func<MainWindowViewModel?> viewModel,
    Func<ISettingsStore?> settings,
    Func<SelectedTracks> selection)
{
    /// <summary>Plays the selection as the Play Now action says; the whole view when nothing is selected and that is the action.</summary>
    public Task PlayNowAsync()
    {
        if (viewModel()?.NowPlaying is not { } nowPlaying) return Task.CompletedTask;
        var tracks = selection();
        var action = Get(PlayActionSettings.PlayNow);
        if (tracks.First is not { } first) return action == PlayNowAction.PlayAll ? nowPlaying.PlayNowAsync(tracks.View) : Task.CompletedTask;
        return action switch
        {
            PlayNowAction.PlayAll when tracks.IsSingle => nowPlaying.PlayNowAsync(tracks.View, tracks.FirstRow),
            PlayNowAction.PlayAlbum when tracks.IsSingle => nowPlaying.PlayAlbumNowAsync(first, startAtTrack: true),
            PlayNowAction.QueueNextAndPlay => nowPlaying.QueueNextAndPlayAsync(tracks),
            _ => nowPlaying.PlayNowAsync(tracks),
        };
    }

    /// <summary>Plays the whole album of the first selected <b>Track</b>, if it is on one.</summary>
    public Task PlayAlbumNowAsync() => WithSelection((nowPlaying, tracks) => nowPlaying.PlayAlbumNowAsync(tracks.First!.Value, startAtTrack: false));

    /// <summary>
    /// Plays the whole view in random order, beginning with the selected <b>Track</b> that was clicked (or
    /// moved to by key) last; with a random one when nothing is selected.
    /// </summary>
    public Task PlayShuffledAsync()
    {
        var tracks = selection();
        return viewModel()?.NowPlaying.PlayShuffledAsync(tracks.View, tracks.LeadRow is >= 0 and var row ? row : null) ?? Task.CompletedTask;
    }

    public Task QueueNextAsync() => WithSelection((nowPlaying, tracks) => nowPlaying.QueueNextAsync(tracks));

    public Task QueueLastAsync() => WithSelection((nowPlaying, tracks) => nowPlaying.QueueLastAsync(tracks));

    /// <summary>Queues the album of the first selected <b>Track</b>; it has no <b>Command</b>.</summary>
    public Task QueueAlbumNextAsync() => WithSelection((nowPlaying, tracks) => nowPlaying.QueueAlbumNextAsync(tracks.First!.Value));

    /// <summary>The <b>Command</b> that double-clicking a <b>Track</b> runs now.</summary>
    public string DoubleClickCommand() => CommandOf(Get(
        viewModel()?.NowPlaying.Current.State == PlayerState.Playing ? PlayActionSettings.DoubleClickWhenPlaying : PlayActionSettings.DoubleClickWhenStopped));

    /// <summary>The <b>Command</b> a double-click action runs.</summary>
    public static string CommandOf(DoubleClickAction action) => action switch
    {
        DoubleClickAction.QueueNext => CommandNames.PlaybackPlayNext,
        DoubleClickAction.QueueLast => CommandNames.PlaybackPlayLast,
        DoubleClickAction.PlayShuffled => CommandNames.PlaybackPlayAllInPanelShuffled,
        _ => CommandNames.PlaybackPlayNow,
    };

    private T Get<T>(Setting<T> setting) => settings() is { } store ? store.Get(setting) : setting.Default;

    /// <summary>Runs <paramref name="run"/>, unless nothing is selected.</summary>
    private Task WithSelection(Func<INowPlaying, SelectedTracks, Task> run) =>
        viewModel()?.NowPlaying is { } nowPlaying && selection() is { FirstRow: >= 0 } tracks ? run(nowPlaying, tracks) : Task.CompletedTask;
}
