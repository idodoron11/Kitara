using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kitara.App.Features.TrackList;
using Kitara.App.Localisation;
using Kitara.Playback;

namespace Kitara.App.Features.PlayerBar;

/// <summary>
/// The player bar in its basic form: the open file's name, elapsed and total time, the progress bar
/// and the play/pause, stop and seek commands. UI-thread-only (see <see cref="PlayerViewModel"/>).
/// </summary>
public sealed partial class PlayerBarViewModel : PlayerViewModel, IPlayingTrackDisplay
{
    private TimeSpan _duration;
    private (string Path, string Label)? _track;

    public PlayerBarViewModel(IPlayer player) : base(player) => Apply(player.Current);

    /// <summary>
    /// What is open: "Artist - Title" for a <b>Library</b> <b>Track</b> (see <see cref="ShowTrack"/>),
    /// otherwise the file's name (no folder); empty with no file.
    /// </summary>
    [ObservableProperty]
    public partial string DisplayName { get; private set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PlayPauseCommand), nameof(StopCommand), nameof(SeekCommand))]
    public partial bool HasFile { get; private set; }

    [ObservableProperty]
    public partial bool IsPlaying { get; private set; }

    /// <summary>Where playback is, as m:ss (h:mm:ss from one hour); empty with no file.</summary>
    [ObservableProperty]
    public partial string ElapsedText { get; private set; } = "";

    /// <summary>The open file's duration, as m:ss (h:mm:ss from one hour); empty with no file.</summary>
    [ObservableProperty]
    public partial string TotalText { get; private set; } = "";

    /// <summary>The fraction of the track played, 0 to 1.</summary>
    [ObservableProperty]
    public partial double Progress { get; private set; }

    [RelayCommand(CanExecute = nameof(HasFile))]
    private void PlayPause() => Player.TogglePlayPause();

    [RelayCommand(CanExecute = nameof(HasFile))]
    private void Stop() => Player.Stop();

    /// <summary>Seeks to a fraction (0 to 1) of the track.</summary>
    [RelayCommand(CanExecute = nameof(CanSeek))]
    private void Seek(double fraction) =>
        Player.Seek(TimeSpan.FromTicks((long)(Math.Clamp(fraction, 0, 1) * _duration.Ticks)));

    private bool CanSeek(double fraction) => HasFile;

    /// <summary>
    /// Moves the position by <paramref name="by"/> (back when negative), stopping at the start; the
    /// player stops at the end. Does nothing with no file or while stopped.
    /// </summary>
    public void Skip(TimeSpan by)
    {
        if (!HasFile) return;
        var target = Player.Current.Position + by;
        Player.Seek(target < TimeSpan.Zero ? TimeSpan.Zero : target);
    }

    /// <summary>Formats a time as the player bar shows it: m:ss, or h:mm:ss from one hour (seconds truncated).</summary>
    public static string FormatTime(TimeSpan time)
    {
        var hours = (int)time.TotalHours;
        return hours > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{hours}:{time.Minutes:00}:{time.Seconds:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{time.Minutes}:{time.Seconds:00}");
    }

    /// <summary>
    /// Names the <b>Library</b> <b>Track</b> about to open at <paramref name="path"/>: while that file
    /// is open, the bar shows "Artist - Title" (Title alone without an Artist; the file name without
    /// a Title). Another file opened later shows its file name.
    /// </summary>
    public void ShowTrack(string path, string artist, string title)
    {
        _track = (path, title.Length == 0 ? Path.GetFileName(path) : artist.Length == 0 ? title : Message.Format(Strings.PlayingArtistAndTitle, ("artist", artist), ("title", title)));
        Apply(Player.Current);
    }

    /// <summary>Forgets the Track named by <see cref="ShowTrack"/>: a file opened by path shows its file name.</summary>
    public void ForgetTrack() => _track = null;

    protected override void Apply(PlayerSnapshot snapshot)
    {
        var hasFile = snapshot.HasPlayableFile;
        _duration = hasFile ? snapshot.Duration : TimeSpan.Zero;
        DisplayName = !hasFile ? ""
            : _track is { } track && track.Path == snapshot.Path ? track.Label
            : Path.GetFileName(snapshot.Path!);
        HasFile = hasFile;
        IsPlaying = snapshot.State == PlayerState.Playing;
        ElapsedText = hasFile ? FormatTime(snapshot.Position) : "";
        TotalText = hasFile ? FormatTime(snapshot.Duration) : "";
        Progress = hasFile && _duration > TimeSpan.Zero
            ? Math.Clamp(snapshot.Position.Ticks / (double)_duration.Ticks, 0, 1)
            : 0;
    }
}
