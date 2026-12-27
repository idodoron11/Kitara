using Kitara.Library;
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
    private ShuffleSettings _shuffleSettings = new(); // without settings

    public NowPlayingPreferences(INowPlaying nowPlaying, ISettingsStore? settings)
    {
        ArgumentNullException.ThrowIfNull(nowPlaying);
        _nowPlaying = nowPlaying;
        _settings = settings;
        if (settings is null) return;
        settings.Changed += OnSettingsChanged;
        _nowPlaying.SetRepeat(settings.Get(NowPlayingSettings.Repeat));
        _nowPlaying.SetShuffleSettings(ShuffleSettings);
        _nowPlaying.SetShuffle(settings.Get(NowPlayingSettings.Shuffle));
        SetKeepPlayed();
    }

    /// <summary>
    /// The user selected <b>Tracks</b> in the main panel: when playback follows the cursor, the first of
    /// them plays next.
    /// </summary>
    /// <param name="first">Finds it; only asked when it matters.</param>
    public void OnUserSelected(Func<TrackId?> first)
    {
        ArgumentNullException.ThrowIfNull(first);
        if (_settings?.Get(NowPlayingSettings.FollowCursor) == true) _nowPlaying.FollowCursor(first());
    }

    /// <summary>How shuffle orders the list.</summary>
    public ShuffleSettings ShuffleSettings => _settings is null
        ? _shuffleSettings
        : new ShuffleSettings(
            _settings.Get(NowPlayingSettings.ShuffleBy),
            _settings.Get(NowPlayingSettings.ShuffleAlbumTracks),
            _settings.Get(NowPlayingSettings.ShuffleMode),
            _settings.Get(NowPlayingSettings.ShuffleSameArtistBias));

    /// <summary>Changes how shuffle orders the list, as one change of the <b>Preferences</b>.</summary>
    public void SetShuffleSettings(ShuffleSettings value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (_settings is null)
        {
            _shuffleSettings = value;
            _nowPlaying.SetShuffleSettings(value);
            return;
        }

        var edit = _settings.BeginEdit();
        edit.Set(NowPlayingSettings.ShuffleBy, value.By);
        edit.Set(NowPlayingSettings.ShuffleAlbumTracks, value.ShuffleAlbumTracks);
        edit.Set(NowPlayingSettings.ShuffleMode, value.Mode);
        edit.Set(NowPlayingSettings.ShuffleSameArtistBias, value.SameArtistBias);
        edit.Commit();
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

    /// <summary>Turns shuffle on when it is off, and off when it is on.</summary>
    public void ToggleShuffle()
    {
        var on = !(_settings?.Get(NowPlayingSettings.Shuffle) ?? _nowPlaying.Current.IsShuffled);
        if (_settings is null) _nowPlaying.SetShuffle(on);
        else _settings.Set(NowPlayingSettings.Shuffle, on);
    }

    public void Dispose()
    {
        if (_settings is not null) _settings.Changed -= OnSettingsChanged;
    }

    private void OnSettingsChanged(object? sender, SettingsChange change)
    {
        if (change.ChangedIds.Contains(NowPlayingSettings.Repeat.Id)) _nowPlaying.SetRepeat(_settings!.Get(NowPlayingSettings.Repeat));
        _nowPlaying.SetShuffleSettings(ShuffleSettings); // does nothing when they are the same
        if (change.ChangedIds.Contains(NowPlayingSettings.Shuffle.Id)) _nowPlaying.SetShuffle(_settings!.Get(NowPlayingSettings.Shuffle));
        if (change.ChangedIds.Contains(NowPlayingSettings.KeepPlayed.Id)) SetKeepPlayed();
        if (change.ChangedIds.Contains(NowPlayingSettings.FollowCursor.Id) && !_settings!.Get(NowPlayingSettings.FollowCursor)) _nowPlaying.FollowCursor(null);
    }

    // The settings file can be edited by hand.
    private void SetKeepPlayed() => _nowPlaying.SetKeepPlayed(Math.Max(0, _settings!.Get(NowPlayingSettings.KeepPlayed)));
}
