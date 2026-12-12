using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kitara.App.Features.Messages;
using Kitara.App.Features.PlayerBar;
using Kitara.App.Features.Scanning;
using Kitara.App.Features.TrackList;
using Kitara.Library;
using Kitara.Playback;

namespace Kitara.App;

/// <summary>
/// The main window's top-level <c>DataContext</c>. The window's view handles the file dialog and
/// drops and passes paths to <see cref="OpenCommand"/> or the track list's add command; this view
/// model never touches the storage provider. UI-thread-only; disposed by its creator.
/// </summary>
public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private readonly IPlayer player;

    public MainWindowViewModel(IPlayer player, ILibrary library)
    {
        this.player = player;
        PlayerBar = new PlayerBarViewModel(player);
        Message = new MessageBarViewModel(player);
        Scanner = new LibraryScanner(library, Message);
        TrackList = new TrackListViewModel(library, player, PlayerBar, Scanner);
    }

    public PlayerBarViewModel PlayerBar { get; }

    /// <summary>The non-modal message naming why a file could not be opened or played.</summary>
    public MessageBarViewModel Message { get; }

    /// <summary>Runs the <b>Scans</b> that add music and shows them in <see cref="Message"/>.</summary>
    public LibraryScanner Scanner { get; }

    /// <summary>The track list over the open <b>Library</b>.</summary>
    public TrackListViewModel TrackList { get; }

    /// <summary>
    /// Opens the file at the path (it starts playing) without adding it to the Library; the player
    /// bar shows its file name. Failures land in Playback's snapshot.
    /// </summary>
    [RelayCommand]
    private Task OpenAsync(string path)
    {
        PlayerBar.ForgetTrack();
        return player.OpenAsync(path);
    }

    public void Dispose()
    {
        TrackList.Dispose();
        Scanner.Dispose();
        Message.Dispose();
        PlayerBar.Dispose();
    }
}
