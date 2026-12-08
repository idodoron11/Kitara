using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Kitara.Playback;

namespace Kitara.App.Features;

/// <summary>
/// A view model that follows the player's snapshots. UI-thread-only: snapshots arrive on Playback's
/// thread and are applied through <see cref="Dispatcher.UIThread"/>. Its creator disposes it, which
/// ends the subscription (a snapshot already posted is then ignored).
/// </summary>
public abstract class PlayerViewModel : ObservableObject, IDisposable
{
    private bool _disposed;

    protected PlayerViewModel(IPlayer player)
    {
        Player = player;
        Player.Changed += OnPlayerChanged;
    }

    protected IPlayer Player { get; }

    /// <summary>Shows <paramref name="snapshot"/>. Derived constructors call it once with <see cref="IPlayer.Current"/>.</summary>
    protected abstract void Apply(PlayerSnapshot snapshot);

    public void Dispose()
    {
        _disposed = true;
        Player.Changed -= OnPlayerChanged;
        GC.SuppressFinalize(this);
    }

    private void OnPlayerChanged(object? sender, PlayerSnapshot snapshot) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (!_disposed) Apply(snapshot);
        });
}
