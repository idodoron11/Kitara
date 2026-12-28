using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kitara.App.Controls.TrackList;
using Kitara.App.Features.NowPlaying;
using Kitara.Fields;
using Kitara.Library;
using Kitara.Playback;
using Kitara.Settings;

namespace Kitara.App.Features.TrackList;

/// <summary>
/// The track list's state: one immutable <see cref="TrackListRows"/> snapshot of the
/// <b>Library</b>, re-read off the UI thread whenever the Library changes and swapped in whole
/// (no view model per row). Adds music (a <b>Scan</b>), plays a random row, and names the playing
/// <b>Track</b> for the Status column's marker. UI-thread-only (see <see cref="NowPlayingViewModel"/>).
/// </summary>
public sealed partial class TrackListViewModel : NowPlayingViewModel
{
    private readonly ILibrary library;
    private readonly IMusicScans scanner;
    private readonly TrackListQuery query;
    private readonly SettingsFollower follower;
    private bool refreshing;
    private bool refreshPending;

    /// <param name="settings">Holds how the playing Track is set off.</param>
    public TrackListViewModel(ILibrary library, INowPlaying nowPlaying, IMusicScans scanner, ISettingsStore settings) : base(nowPlaying)
    {
        this.library = library;
        this.scanner = scanner;
        query = new TrackListQuery(
            [.. Columns.Select(c => c.Field).OfType<FieldCode>().Append(FieldCode.Album).Distinct()]); // Album: the context menu asks for it
        library.Changed += OnLibraryChanged;
        follower = new SettingsFollower(settings);
        follower.Follow(NowPlayingSettings.HighlightInMainPanel, highlight => Highlight = highlight);
        Apply(nowPlaying.Current);
        Refresh();
    }

    /// <summary>The columns shown: the factory Music columns.</summary>
    public IReadOnlyList<TrackListColumn> Columns { get; } = TrackListColumn.MusicFactory;

    /// <summary>The rows shown, newest read of the Library.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial TrackListRows Rows { get; private set; } = TrackListRows.Empty;

    /// <summary>Whether the Library shows no <b>Tracks</b>.</summary>
    public bool IsEmpty => Rows.Count == 0;

    /// <summary>
    /// The playing <b>Entry</b>'s <b>Track</b> while it plays or is paused; null when stopped or when
    /// a file outside the Library plays.
    /// </summary>
    [ObservableProperty]
    public partial TrackId? PlayingTrack { get; private set; }

    /// <summary>How the playing <b>Track</b> is set off (a <b>Preference</b>).</summary>
    [ObservableProperty]
    public partial PlayingHighlight Highlight { get; private set; }

    protected override void Dispose(bool disposing)
    {
        library.Changed -= OnLibraryChanged;
        follower.Dispose();
        base.Dispose(disposing);
    }

    /// <summary>Adds the folders (scanned recursively) and files to the Library; the message bar shows the <b>Scan</b>.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task AddAsync(IReadOnlyList<string> paths) => scanner.ScanAsync(paths);

    /// <summary>Fills the <b>Now Playing list</b> with every <b>Track</b> in the view and plays a random one.</summary>
    [RelayCommand]
    private Task PlayRandomAsync() => NowPlaying.PlayRandomAsync(Rows.Tracks);

    protected override void Apply(NowPlayingSnapshot snapshot) =>
        PlayingTrack = snapshot.IsPlayingOrPaused ? snapshot.Playing?.Entry.Track : null;

    // Raised on the Library's writer thread.
    private void OnLibraryChanged(object? sender, LibraryChange change) => Dispatcher.UIThread.Post(Refresh);

    /// <summary>Re-reads the rows off the UI thread; changes during a read cause one more read after it.</summary>
    private async void Refresh()
    {
        if (IsDisposed) return;
        if (refreshing)
        {
            refreshPending = true;
            return;
        }

        refreshing = true;
        try
        {
            do
            {
                refreshPending = false;
                var rows = await Task.Run(async () => TrackListRows.Build(await library.ReadTrackListAsync(query), Columns, CellFormat.Text));
                if (IsDisposed) return;
                Rows = rows;
            }
            while (refreshPending);
        }
        catch (Exception ex) when (IsDisposed || ex is ObjectDisposedException)
        {
            // This view model or the Library closed during the read: nothing is shown any more.
        }
        finally
        {
            refreshing = false;
        }
    }
}
