using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kitara.App.Controls.TrackList;
using Kitara.App.Features.PlayerBar;
using Kitara.App.Features.Scanning;
using Kitara.Fields;
using Kitara.Library;
using Kitara.Playback;

namespace Kitara.App.Features.TrackList;

/// <summary>
/// The track list's state: one immutable <see cref="TrackListRows"/> snapshot of the
/// <b>Library</b>, re-read off the UI thread whenever the Library changes and swapped in whole
/// (no view model per row). Adds music (a <b>Scan</b>), plays a row, and names the playing
/// <b>Track</b> for the Status column's marker. UI-thread-only; disposed by its creator.
/// </summary>
public sealed partial class TrackListViewModel : ObservableObject, IDisposable
{
    private readonly ILibrary library;
    private readonly IPlayer player;
    private readonly PlayerBarViewModel playerBar;
    private readonly LibraryScanner scanner;
    private readonly TrackListQuery query;
    private (TrackId Track, string Path)? opened;
    private bool refreshing;
    private bool refreshPending;
    private bool disposed;

    public TrackListViewModel(ILibrary library, IPlayer player, PlayerBarViewModel playerBar, LibraryScanner scanner)
    {
        this.library = library;
        this.player = player;
        this.playerBar = playerBar;
        this.scanner = scanner;
        query = new TrackListQuery([.. Columns.Select(c => c.Field).OfType<FieldCode>()]);
        library.Changed += OnLibraryChanged;
        player.Changed += OnPlayerChanged;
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
    /// The <b>Track</b> this list asked to play while it plays or is paused; null once it stops or
    /// anything else plays.
    /// </summary>
    [ObservableProperty]
    public partial TrackId? PlayingTrack { get; private set; }

    public void Dispose()
    {
        disposed = true;
        library.Changed -= OnLibraryChanged;
        player.Changed -= OnPlayerChanged;
    }

    /// <summary>Adds the folders (scanned recursively) and files to the Library; the message bar shows the <b>Scan</b>.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task AddAsync(IReadOnlyList<string> paths) => scanner.ScanAsync(paths);

    /// <summary>Plays the <b>Track</b> in <paramref name="row"/>, replacing what plays; the player bar shows "Artist - Title".</summary>
    [RelayCommand]
    private async Task PlayAsync(int row)
    {
        var rows = Rows;
        if (row < 0 || row >= rows.Count) return;
        var track = rows.TrackAt(row);
        var path = await library.FindPathAsync(track);
        if (path is null || disposed) return;
        opened = (track, path);
        playerBar.ShowTrack(path, TextOf(rows, row, FieldCode.Artist), TextOf(rows, row, FieldCode.Title));
        await player.OpenAsync(path);
    }

    private string TextOf(TrackListRows rows, int row, FieldCode field)
    {
        for (var c = 0; c < Columns.Count; c++)
        {
            if (Columns[c].Field == field) return rows.Text(row, c);
        }

        return "";
    }

    // Raised on Playback's thread.
    private void OnPlayerChanged(object? sender, PlayerSnapshot snapshot) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (!disposed) ShowPlaying(snapshot);
        });

    private void ShowPlaying(PlayerSnapshot snapshot) =>
        PlayingTrack = opened is { } track && snapshot.IsPlayingOrPaused && snapshot.Path == track.Path ? track.Track : null;

    // Raised on the Library's writer thread.
    private void OnLibraryChanged(object? sender, LibraryChange change) => Dispatcher.UIThread.Post(Refresh);

    /// <summary>Re-reads the rows off the UI thread; changes during a read cause one more read after it.</summary>
    private async void Refresh()
    {
        if (disposed) return;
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
                if (disposed) return;
                Rows = rows;
            }
            while (refreshPending);
        }
        catch (Exception ex) when (disposed || ex is ObjectDisposedException)
        {
            // This view model or the Library closed during the read: nothing is shown any more.
        }
        finally
        {
            refreshing = false;
        }
    }
}
