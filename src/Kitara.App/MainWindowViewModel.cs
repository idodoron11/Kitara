using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kitara.App.Features.Equaliser;
using Kitara.App.Features.Messages;
using Kitara.App.Features.NowPlaying;
using Kitara.App.Features.PlayerBar;
using Kitara.App.Features.PlayingTracks;
using Kitara.App.Features.Scanning;
using Kitara.App.Features.TrackList;
using Kitara.App.Features.Volume;
using Kitara.Library;
using Kitara.Playback;
using Kitara.Settings;

namespace Kitara.App;

/// <summary>
/// The main window's top-level <c>DataContext</c>. The window's view handles the file dialog and
/// drops and passes paths to <see cref="OpenCommand"/> or the track list's add command; this view
/// model never touches the storage provider. UI-thread-only; disposed by its creator.
/// </summary>
public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    /// <param name="settings">Holds the <b>Preferences</b> of Now Playing, of the volume, of the equaliser and of how the lists set off what plays, and the Playing Tracks <b>Panel</b>'s <b>UI state</b>.</param>
    /// <param name="equaliserPresets">The <b>Equaliser presets</b> to choose from.</param>
    public MainWindowViewModel(INowPlaying nowPlaying, ILibrary library, ISettingsStore settings, EqualiserPresetStore equaliserPresets)
    {
        NowPlaying = nowPlaying;
        Library = library;
        NowPlayingPreferences = new NowPlayingPreferences(nowPlaying, settings);
        Volume = new VolumeViewModel(nowPlaying, settings);
        Equaliser = new EqualiserViewModel(nowPlaying, settings, equaliserPresets);
        PlayerBar = new PlayerBarViewModel(nowPlaying, NowPlayingPreferences, Volume);
        Message = new MessageBarViewModel(nowPlaying);
        Scanner = new LibraryScanner(library, Message);
        TrackList = new TrackListViewModel(library, nowPlaying, Scanner, settings);
        PlayingTracks = new PlayingTracksViewModel(nowPlaying, library, settings);
    }

    /// <summary>What Kitara plays; its creator disposes it.</summary>
    public INowPlaying NowPlaying { get; }

    /// <summary>What Now Playing keeps to: Repeat, Shuffle and the shuffle settings.</summary>
    public NowPlayingPreferences NowPlayingPreferences { get; }

    /// <summary>The open <b>Library</b>; its creator disposes it.</summary>
    public ILibrary Library { get; }

    public PlayerBarViewModel PlayerBar { get; }

    /// <summary>The volume and mute.</summary>
    public VolumeViewModel Volume { get; }

    /// <summary>The equaliser.</summary>
    public EqualiserViewModel Equaliser { get; }

    /// <summary>The non-modal message naming why a file could not be opened or played.</summary>
    public MessageBarViewModel Message { get; }

    /// <summary>Runs the <b>Scans</b> that add music and shows them in <see cref="Message"/>.</summary>
    public LibraryScanner Scanner { get; }

    /// <summary>The track list over the open <b>Library</b>.</summary>
    public TrackListViewModel TrackList { get; }

    /// <summary>The Playing Tracks <b>Panel</b>.</summary>
    public PlayingTracksViewModel PlayingTracks { get; }

    /// <summary>The user selected <b>Tracks</b> in the track list; see <see cref="NowPlayingPreferences.OnUserSelected"/>.</summary>
    public void OnUserSelected(Func<TrackId?> first) => NowPlayingPreferences.OnUserSelected(first);

    /// <summary>
    /// Plays the file at the path as the only <b>Entry</b> of the <b>Now Playing list</b>, without
    /// adding it to the Library. Failures land in Now Playing's snapshot.
    /// </summary>
    [RelayCommand]
    private Task OpenAsync(string path) => NowPlaying.PlayFileAsync(path);

    public void Dispose()
    {
        PlayingTracks.Dispose();
        TrackList.Dispose();
        Scanner.Dispose();
        Message.Dispose();
        PlayerBar.Dispose();
        Equaliser.Dispose();
        Volume.Dispose();
        NowPlayingPreferences.Dispose();
    }
}
