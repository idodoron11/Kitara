using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kitara.App.Commands;
using Kitara.App.Controls.TrackList;
using Kitara.App.Features.NowPlaying;
using Kitara.App.Localisation;
using Kitara.Library;
using Kitara.Playback;
using Kitara.Settings;

namespace Kitara.App.Features.PlayingTracks;

/// <summary>
/// The Playing Tracks <b>Panel</b>'s state: the <b>Now Playing list</b>, or the playing <b>Entry</b>
/// and its <b>Upcoming entries</b>, and which of them plays. UI-thread-only (see <see cref="NowPlayingViewModel"/>).
/// </summary>
public sealed partial class PlayingTracksViewModel : NowPlayingViewModel
{
    /// <summary>The most rows the view of <b>Upcoming entries</b> has, the playing one included.</summary>
    public const int UpcomingRows = 100;

    private readonly ISettingsStore? _settings;
    private ListChange? _lastChange; // what LastChangeText was made for
    private (Entry? Playing, IReadOnlyList<Entry> Upcoming)? _upcomingShown; // what Entries was made from, in that view

    /// <param name="settings">Keeps what the Panel shows as <b>UI state</b>, and holds how the playing Entry is set off; without it both are at their <b>Defaults</b> at first.</param>
    public PlayingTracksViewModel(INowPlaying nowPlaying, ILibrary library, ISettingsStore? settings) : base(nowPlaying)
    {
        _settings = settings;
        Texts = new EntryTexts(library);
        if (settings is not null)
        {
            settings.Changed += OnSettingsChanged;
            ShowsUpcoming = settings.Get(UiStateSettings.PlayingTracksShowUpcoming);
            Highlight = settings.Get(NowPlayingSettings.HighlightInPlayingTracks);
        }

        Apply(nowPlaying.Current);
    }

    /// <summary>The <b>Entries</b> shown, in order. The same object until they change.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<Entry> Entries { get; private set; } = [];

    /// <summary>The playing <b>Entry</b>, also while paused or stopped.</summary>
    [ObservableProperty]
    public partial EntryId? PlayingEntry { get; private set; }

    /// <summary>The <b>Entries</b> on the <b>Skip list</b>. The same object until they change.</summary>
    [ObservableProperty]
    public partial IReadOnlySet<EntryId> Skipped { get; private set; } = NowPlayingSnapshot.Empty.Skipped;

    /// <summary>The playing <b>Entry</b> is paused or stopped.</summary>
    [ObservableProperty]
    public partial bool IsSilent { get; private set; }

    /// <summary>Only the playing <b>Entry</b> and the <b>Upcoming entries</b> show, in the order they play.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    public partial bool ShowsUpcoming { get; private set; }

    /// <summary>How the playing <b>Entry</b> is set off (a <b>Preference</b>).</summary>
    [ObservableProperty]
    public partial PlayingHighlight Highlight { get; private set; }

    /// <summary>The user's last change of the list, as Undo names it; null without one.</summary>
    [ObservableProperty]
    public partial string? LastChangeText { get; private set; }

    /// <summary>The Panel's header.</summary>
    public string Title => ShowsUpcoming ? Strings.UpcomingTracksTitle : Strings.PlayingTracksTitle;

    /// <summary>What the rows show.</summary>
    public EntryTexts Texts { get; }

    /// <summary>Starts the <b>Entry</b>.</summary>
    [RelayCommand]
    private void Play(EntryId entry) => NowPlaying.PlayEntry(entry);

    /// <summary>Switches between the whole list and the <b>Upcoming entries</b>, and remembers it.</summary>
    public void ToggleShowsUpcoming()
    {
        ShowsUpcoming = !ShowsUpcoming;
        _settings?.Set(UiStateSettings.PlayingTracksShowUpcoming, ShowsUpcoming);
        ShowEntries(NowPlaying.Current);
    }

    /// <summary>Takes <b>Entries</b> out of the list.</summary>
    public void Remove(IReadOnlyCollection<EntryId> entries) => NowPlaying.Remove(entries, ShowsUpcoming);

    /// <summary>Moves <b>Entries</b> to after <paramref name="after"/>, or to the start for null, in the order shown.</summary>
    public void Move(IReadOnlyCollection<EntryId> entries, EntryId? after) => NowPlaying.Move(entries, after, ShowsUpcoming);

    /// <summary>Makes <b>Queued entries</b> ordinary ones.</summary>
    public void RemoveFromQueue(IReadOnlyCollection<EntryId> entries) => NowPlaying.RemoveFromQueue(entries);

    /// <summary>Puts each of the <b>Entries</b> on the <b>Skip list</b>, or takes it off.</summary>
    public void ToggleSkip(IReadOnlyCollection<EntryId> entries) => NowPlaying.ToggleSkip(entries);

    /// <summary>Takes every <b>Entry</b> out of the list.</summary>
    public void Clear() => NowPlaying.Clear();

    /// <summary>Takes out all before the first of <paramref name="entries"/>, if there are any.</summary>
    public void ClearBefore(IReadOnlyCollection<EntryId> entries) => NowPlaying.ClearBefore(entries);

    /// <summary>Takes back the user's last change of the list.</summary>
    public void Undo() => NowPlaying.Undo();

    /// <summary>Clears what playback stops after when it is set; else has it stop after the first of <paramref name="entries"/>.</summary>
    public void ToggleStopAfter(IReadOnlyList<EntryId> entries) =>
        NowPlaying.SetStopAfter(NowPlaying.Current.StopAfter is null && entries is [var first, ..] ? first : null);

    /// <summary>What the context menu has to know when <paramref name="selected"/> are selected.</summary>
    public PlayingTracksSelection SelectionForMenu(IReadOnlyList<EntryId> selected)
    {
        var now = NowPlaying.Current;
        var stopAfter = now.StopAfter is not { } target ? null
            : now.Playing?.Entry.Id == target ? now.Playing.Entry
            : now.Entries.FirstOrDefault(entry => entry.Id == target);
        return new PlayingTracksSelection
        {
            Count = selected.Count,
            HasQueued = now.Queued.Select(entry => entry.Id).Intersect(selected).Any(),
            IsSkipped = selected is [var first, ..] && now.Skipped.Contains(first),
            WillPlay = selected is [var only] && (now.IsShuffled || now.Repeat == RepeatMode.All || !IsBeforePlaying(only)),
            StopsAfter = stopAfter is null ? null : Texts.Of(stopAfter) is { Title.Length: > 0 } text ? text.Title : Path.GetFileName(stopAfter.Path),
        };

        // In list order what comes before the playing Entry has had its turn, unless it is queued.
        bool IsBeforePlaying(EntryId id) => now.Queued.All(entry => entry.Id != id) && now.Playing is { } playing
            && now.Entries.FirstOrDefault(entry => entry.Id == id || entry.Id == playing.Entry.Id)?.Id == id && id != playing.Entry.Id
            && now.Entries.Any(entry => entry.Id == playing.Entry.Id);
    }

    /// <summary>The user selected rows here, so what they selected in the main panel does not play next.</summary>
    public void OnUserSelected() => NowPlaying.FollowCursor(null);

    protected override void Dispose(bool disposing)
    {
        if (_settings is not null) _settings.Changed -= OnSettingsChanged;
        Texts.Dispose();
        base.Dispose(disposing);
    }

    protected override void Apply(NowPlayingSnapshot snapshot)
    {
        ShowEntries(snapshot);
        PlayingEntry = snapshot.Playing?.Entry.Id;
        Skipped = snapshot.Skipped;
        IsSilent = snapshot.State != PlayerState.Playing;
        if (snapshot.LastChange == _lastChange) return;
        _lastChange = snapshot.LastChange;
        LastChangeText = _lastChange is null ? null : TextOf(_lastChange);
    }

    private static string TextOf(ListChange change) => Message.Format(change.Kind switch
    {
        ListChangeKind.Add => Strings.UndoListAdd,
        ListChangeKind.Move => Strings.UndoListMove,
        ListChangeKind.Remove => Strings.UndoListRemove,
        ListChangeKind.Replace => Strings.UndoListReplace,
        _ => Strings.UndoListClear,
    }, ("count", change.Count));

    private void ShowEntries(NowPlayingSnapshot snapshot)
    {
        if (!ShowsUpcoming)
        {
            _upcomingShown = null;
            Entries = snapshot.Entries;
            return;
        }

        // Most snapshots only move the position.
        var playing = snapshot.Playing?.Entry;
        if (_upcomingShown is { } shown && ReferenceEquals(shown.Playing, playing) && ReferenceEquals(shown.Upcoming, snapshot.Upcoming)) return;
        _upcomingShown = (playing, snapshot.Upcoming);
        Entries = [.. (playing is null ? snapshot.Upcoming : snapshot.Upcoming.Prepend(playing)).Take(UpcomingRows)];
    }

    private void OnSettingsChanged(object? sender, SettingsChange change)
    {
        if (!change.ChangedIds.Contains(NowPlayingSettings.HighlightInPlayingTracks.Id)) return;
        Dispatcher.UIThread.Post(() => Highlight = _settings!.Get(NowPlayingSettings.HighlightInPlayingTracks));
    }
}
