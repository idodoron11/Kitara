using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kitara.Playback;

namespace Kitara.App.Features.PlayerBar;

/// <summary>
/// The player bar (UI-24, basic): the open file's name and the play/pause toggle. UI-thread-only:
/// Playback's snapshots arrive on Playback's thread and are applied through <see cref="Dispatcher.UIThread"/>.
/// Its creator disposes it, which ends the subscription.
/// </summary>
public sealed partial class PlayerBarViewModel : ObservableObject, IDisposable
{
    private readonly IPlayer _player;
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
    [NotifyCanExecuteChangedFor(nameof(PlayPauseCommand))]
    public partial bool HasFile { get; private set; }

    [ObservableProperty]
    public partial bool IsPlaying { get; private set; }

    [RelayCommand(CanExecute = nameof(HasFile))]
    private void PlayPause() => _player.TogglePlayPause();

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
        FileName = hasFile ? Path.GetFileName(snapshot.Path!) : "";
        HasFile = hasFile;
        IsPlaying = snapshot.State == PlayerState.Playing;
    }
}
