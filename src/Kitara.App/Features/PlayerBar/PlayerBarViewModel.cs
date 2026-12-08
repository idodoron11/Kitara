using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kitara.Playback;

namespace Kitara.App.Features.PlayerBar;

/// <summary>
/// The player bar (UI-24, basic): the open file's name, elapsed and total time, the progress bar
/// and the play/pause, stop and seek commands. UI-thread-only: Playback's snapshots arrive on
/// Playback's thread and are applied through <see cref="Dispatcher.UIThread"/>. Its creator
/// disposes it, which ends the subscription.
/// </summary>
public sealed partial class PlayerBarViewModel : ObservableObject, IDisposable
{
    private readonly IPlayer _player;
    private TimeSpan _duration;
    private bool _disposed;

    public PlayerBarViewModel(IPlayer player)
    {
        _player = player;
        _player.Changed += OnPlayerChanged;
        Apply(_player.Current);
    }

    /// <summary>The open file's name (no folder); empty with no file.</summary>
    [ObservableProperty]
    public partial string FileName { get; private set; } = "";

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
    private void PlayPause() => _player.TogglePlayPause();

    [RelayCommand(CanExecute = nameof(HasFile))]
    private void Stop() => _player.Stop();

    /// <summary>Seeks to a fraction (0 to 1) of the track.</summary>
    [RelayCommand(CanExecute = nameof(CanSeek))]
    private void Seek(double fraction) =>
        _player.Seek(TimeSpan.FromTicks((long)(Math.Clamp(fraction, 0, 1) * _duration.Ticks)));

    private bool CanSeek(double fraction) => HasFile;

    /// <summary>Formats a time as the player bar shows it: m:ss, or h:mm:ss from one hour (seconds truncated).</summary>
    public static string FormatTime(TimeSpan time)
    {
        var hours = (int)time.TotalHours;
        return hours > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{hours}:{time.Minutes:00}:{time.Seconds:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{time.Minutes}:{time.Seconds:00}");
    }

    public void Dispose()
    {
        _disposed = true;
        _player.Changed -= OnPlayerChanged;
    }

    private void OnPlayerChanged(object? sender, PlayerSnapshot snapshot) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (!_disposed) Apply(snapshot);
        });

    private void Apply(PlayerSnapshot snapshot)
    {
        var hasFile = snapshot.Path is not null && snapshot.LastError is null;
        _duration = hasFile ? snapshot.Duration : TimeSpan.Zero;
        FileName = hasFile ? Path.GetFileName(snapshot.Path!) : "";
        HasFile = hasFile;
        IsPlaying = snapshot.State == PlayerState.Playing;
        ElapsedText = hasFile ? FormatTime(snapshot.Position) : "";
        TotalText = hasFile ? FormatTime(snapshot.Duration) : "";
        Progress = hasFile && _duration > TimeSpan.Zero
            ? Math.Clamp(snapshot.Position.Ticks / (double)_duration.Ticks, 0, 1)
            : 0;
    }
}
