using Kitara.App.Commands;
using Kitara.App.Controls.TrackList;
using Kitara.App.Localisation;
using Kitara.Fields;
using Kitara.Library;
using Kitara.Playback;
using Kitara.Settings;

namespace Kitara.App.Features.NowPlaying;

/// <summary>The answer to the question about <b>Tracks</b> that are already in the <b>Now Playing list</b>.</summary>
/// <param name="AddAll">Add them again; otherwise only the others are added.</param>
/// <param name="Remember">Do the same from now on, without asking.</param>
public sealed record DuplicateAnswer(bool AddAll, bool Remember);

/// <summary>
/// Plays and queues what the track list has selected, the way the user's <b>Preferences</b> say
/// (<see cref="PlayActionSettings"/>). UI-thread-only.
/// </summary>
/// <param name="viewModel">Gives the main window's view model when an action runs; nothing happens without one.</param>
/// <param name="settings">Gives the settings when an action runs; the <b>Defaults</b> apply without them.</param>
/// <param name="selection">Gives the <b>Tracks</b> selected in the track list.</param>
/// <param name="askAboutDuplicates">Asks the user about duplicates, given the question's text and their names; null when the question is closed unanswered.</param>
public sealed class PlayActions(
    Func<MainWindowViewModel?> viewModel,
    Func<ISettingsStore?> settings,
    Func<SelectedTracks> selection,
    Func<string, string, Task<DuplicateAnswer?>> askAboutDuplicates)
{
    /// <summary>How many duplicates the question names; it counts the rest.</summary>
    private const int NamedDuplicates = 10;

    private bool _asking;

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
            PlayNowAction.QueueNextAndPlay => AddAsync(duplicates => nowPlaying.QueueNextAndPlayAsync(tracks, duplicates)),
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

    public Task QueueNextAsync() => WithSelection((nowPlaying, tracks) => AddAsync(duplicates => nowPlaying.QueueNextAsync(tracks, duplicates)));

    public Task QueueLastAsync() => WithSelection((nowPlaying, tracks) => AddAsync(duplicates => nowPlaying.QueueLastAsync(tracks, duplicates)));

    /// <summary>Queues the album of the first selected <b>Track</b>; it has no <b>Command</b>.</summary>
    public Task QueueAlbumNextAsync() => WithSelection((nowPlaying, tracks) => AddAsync(duplicates => nowPlaying.QueueAlbumNextAsync(tracks.First!.Value, duplicates)));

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

    /// <summary>Runs <paramref name="add"/>, asking the user first when it finds duplicates and the <b>Preferences</b> say so.</summary>
    private async Task AddAsync(Func<DuplicateTracks, Task<IReadOnlyList<TrackId>>> add)
    {
        if (_asking) return; // Hotkeys work over the question too
        var found = await add(Get(PlayActionSettings.Duplicates) switch
        {
            DuplicateWarning.AddAll => DuplicateTracks.Add,
            DuplicateWarning.LeaveOut => DuplicateTracks.LeaveOut,
            _ => DuplicateTracks.Report,
        });
        if (found.Count == 0 || _asking) return;
        _asking = true;
        DuplicateAnswer? answer;
        try
        {
            answer = await askAboutDuplicates(Message.Format(Strings.DuplicatesQuestion, ("count", found.Count)), await NamesOfAsync(found));
        }
        finally
        {
            _asking = false;
        }

        if (answer is null) return;
        if (answer.Remember) settings()?.Set(PlayActionSettings.Duplicates, answer.AddAll ? DuplicateWarning.AddAll : DuplicateWarning.LeaveOut);
        await add(answer.AddAll ? DuplicateTracks.Add : DuplicateTracks.LeaveOut);
    }

    /// <summary>The first of <paramref name="tracks"/>, one name per line, and how many more there are.</summary>
    private async Task<string> NamesOfAsync(IReadOnlyList<TrackId> tracks)
    {
        if (viewModel()?.Library is not { } library) return "";
        TrackId[] named = [.. tracks.Take(NamedDuplicates)];
        var fields = await library.ReadFieldsAsync(named, TrackName.Fields);
        var paths = await library.FindPathsAsync(named);
        var names = named.Where(paths.ContainsKey).Select(track => TrackName.Of(fields.GetValueOrDefault(track, FieldValues.Empty), paths[track]));
        if (tracks.Count > named.Length) names = names.Append(Message.Format(Strings.DuplicatesMore, ("count", tracks.Count - named.Length)));
        return string.Join(Environment.NewLine, names);
    }
}
