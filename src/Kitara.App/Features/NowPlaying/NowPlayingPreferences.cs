using Kitara.Playback;
using Kitara.Settings;

namespace Kitara.App.Features.NowPlaying;

/// <summary>
/// Keeps Now Playing at what its <b>Preferences</b> say, from the start and whenever they change, and
/// changes them for its buttons and <b>Commands</b>. Without settings (tests that need none) a change
/// goes to Now Playing alone. Its creator disposes it.
/// </summary>
public sealed class NowPlayingPreferences : IDisposable
{
    private readonly INowPlaying _nowPlaying;
    private readonly ISettingsStore? _settings;

    public NowPlayingPreferences(INowPlaying nowPlaying, ISettingsStore? settings)
    {
        ArgumentNullException.ThrowIfNull(nowPlaying);
        _nowPlaying = nowPlaying;
        _settings = settings;
        if (settings is null) return;
        settings.Changed += OnSettingsChanged;
        _nowPlaying.SetRepeat(settings.Get(NowPlayingSettings.Repeat));
    }

    /// <summary>Sets Repeat to the mode after the one now: off, all, one, off.</summary>
    public void CycleRepeat()
    {
        var next = (_settings?.Get(NowPlayingSettings.Repeat) ?? _nowPlaying.Current.Repeat) switch
        {
            RepeatMode.Off => RepeatMode.All,
            RepeatMode.All => RepeatMode.One,
            _ => RepeatMode.Off,
        };
        if (_settings is null) _nowPlaying.SetRepeat(next);
        else _settings.Set(NowPlayingSettings.Repeat, next);
    }

    public void Dispose()
    {
        if (_settings is not null) _settings.Changed -= OnSettingsChanged;
    }

    private void OnSettingsChanged(object? sender, SettingsChange change)
    {
        if (change.ChangedIds.Contains(NowPlayingSettings.Repeat.Id)) _nowPlaying.SetRepeat(_settings!.Get(NowPlayingSettings.Repeat));
    }
}
