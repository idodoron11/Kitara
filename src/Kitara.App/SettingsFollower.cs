using Avalonia.Threading;
using Kitara.Settings;

namespace Kitara.App;

/// <summary>
/// Applies settings now and whenever they change, until it is disposed, so that what follows a setting
/// cannot apply it at start and then miss its changes. Its creator disposes it.
/// </summary>
/// <param name="settings">The store the settings are followed in.</param>
/// <param name="onUiThread">
/// Apply on the UI thread: at once when already there, else posted to it, and dropped if this is
/// disposed first. When false, each value is applied on the thread that follows or changes the setting.
/// </param>
public sealed class SettingsFollower(ISettingsStore settings, bool onUiThread = true) : IDisposable
{
    private readonly List<EventHandler<SettingsChange>> _handlers = [];
    private volatile bool _disposed; // settings can change on any thread

    /// <summary>Passes the setting's value to <paramref name="apply"/>, now and whenever it changes.</summary>
    public void Follow<T>(Setting<T> setting, Action<T> apply)
    {
        ArgumentNullException.ThrowIfNull(setting);
        ArgumentNullException.ThrowIfNull(apply);
        Follow([setting], () => apply(settings.Get(setting)));
    }

    /// <summary>
    /// Treats several settings as one: runs <paramref name="apply"/>, which reads them, now and once for
    /// each commit that changes any of them.
    /// </summary>
    public void Follow(IReadOnlyList<Setting> followed, Action apply)
    {
        ArgumentNullException.ThrowIfNull(followed);
        ArgumentNullException.ThrowIfNull(apply);
        ObjectDisposedException.ThrowIf(_disposed, this);
        _handlers.Add(OnChanged);
        settings.Changed += OnChanged; // before the first value is read, so no change falls in between
        Run(apply);

        void OnChanged(object? sender, SettingsChange change)
        {
            if (followed.Any(setting => change.ChangedIds.Contains(setting.Id))) Run(apply);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        foreach (var handler in _handlers) settings.Changed -= handler;
        _handlers.Clear();
    }

    private void Run(Action apply)
    {
        if (!onUiThread || Dispatcher.UIThread.CheckAccess()) ApplyUnlessDisposed();
        else Dispatcher.UIThread.Post(ApplyUnlessDisposed);

        void ApplyUnlessDisposed()
        {
            if (!_disposed) apply();
        }
    }
}
