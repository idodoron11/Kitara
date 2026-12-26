using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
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
        IsSilent = snapshot.State != PlayerState.Playing;
    }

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
