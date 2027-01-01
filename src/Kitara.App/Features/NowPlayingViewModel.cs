using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Kitara.Playback;

namespace Kitara.App.Features;

/// <summary>
/// A view model that follows Now Playing's snapshots. UI-thread-only: snapshots arrive on Now
/// Playing's thread and are applied through <see cref="Dispatcher.UIThread"/>. Its creator disposes it, which
/// ends the subscription (a snapshot already posted is then ignored).
/// </summary>
public abstract class NowPlayingViewModel : ObservableObject, IDisposable
{
    protected NowPlayingViewModel(INowPlaying nowPlaying)
    {
        NowPlaying = nowPlaying;
        NowPlaying.Changed += OnNowPlayingChanged;
    }

    protected INowPlaying NowPlaying { get; }

    /// <summary>Nothing is shown any more; work that ends later checks it.</summary>
    protected bool IsDisposed { get; private set; }

    /// <summary>Shows <paramref name="snapshot"/>. Derived constructors call it once with <see cref="INowPlaying.Current"/>.</summary>
    protected abstract void Apply(NowPlayingSnapshot snapshot);

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Ends the subscription; a derived class that follows more ends that too.</summary>
    protected virtual void Dispose(bool disposing)
    {
        IsDisposed = true;
        NowPlaying.Changed -= OnNowPlayingChanged;
    }

    private void OnNowPlayingChanged(object? sender, NowPlayingSnapshot snapshot) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsDisposed) Apply(snapshot);
        });
}
