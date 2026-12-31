using Kitara.Library;
using Kitara.Playback;
using Kitara.Settings;

namespace Kitara.App.Features.NowPlaying;

/// <summary>
/// Keeps Now Playing at what its <b>Preferences</b> say, from the start and whenever they change, and
/// changes them for its buttons and <b>Commands</b>. Its creator disposes it.
/// </summary>
public sealed class NowPlayingPreferences : IDisposable
{
    private readonly INowPlaying _nowPlaying;
    private readonly ISettingsStore _settings;
    private readonly SettingsFollower _follower;

    public NowPlayingPreferences(INowPlaying nowPlaying, ISettingsStore settings)
    {
        ArgumentNullException.ThrowIfNull(nowPlaying);
        ArgumentNullException.ThrowIfNull(settings);
        _nowPlaying = nowPlaying;
        _settings = settings;
        _follower = new SettingsFollower(settings, onUiThread: false); // Now Playing takes calls from any thread
        _follower.Follow(NowPlayingSettings.Repeat, _nowPlaying.SetRepeat);
        _follower.Follow(NowPlayingSettings.AllShuffleSettings, () => _nowPlaying.SetShuffleSettings(ShuffleSettings));
        _follower.Follow(NowPlayingSettings.Shuffle, _nowPlaying.SetShuffle);
        _follower.Follow(NowPlayingSettings.AllOutputSettings, () =>
        {
            var (device, isExclusive, fixedRate) = NowPlayingSettings.OutputIn(settings);
            _nowPlaying.SetOutputDevice(device, isExclusive, fixedRate);
        });
        _follower.Follow(NowPlayingSettings.AllBufferSettings, () => _nowPlaying.SetBufferLength(NowPlayingSettings.BufferLengthIn(settings)));
        _follower.Follow(NowPlayingSettings.SmoothFades, _nowPlaying.SetSmoothFades);
        _follower.Follow(NowPlayingSettings.AllCrossfadeSettings, () => _nowPlaying.SetCrossfade(CrossfadeSettings));
        _follower.Follow(NowPlayingSettings.KeepPlayed, count => _nowPlaying.SetKeepPlayed(Math.Max(0, count))); // the settings file can be edited by hand
        _follower.Follow(NowPlayingSettings.FollowCursor, follows =>
        {
            if (!follows) _nowPlaying.FollowCursor(null);
        });
    }

    /// <summary>
    /// The user selected <b>Tracks</b> in the main panel: when playback follows the cursor, the first of
    /// them plays next.
    /// </summary>
    /// <param name="first">Finds it; only asked when it matters.</param>
    public void OnUserSelected(Func<TrackId?> first)
    {
        ArgumentNullException.ThrowIfNull(first);
        if (_settings.Get(NowPlayingSettings.FollowCursor)) _nowPlaying.FollowCursor(first());
    }

    /// <summary>How shuffle orders the list.</summary>
    public ShuffleSettings ShuffleSettings => new(
        _settings.Get(NowPlayingSettings.ShuffleBy),
        _settings.Get(NowPlayingSettings.ShuffleAlbumTracks),
        _settings.Get(NowPlayingSettings.ShuffleMode),
        _settings.Get(NowPlayingSettings.ShuffleSameArtistBias));

    /// <summary>How <b>Tracks</b> overlap the one before; null while they don't. The settings file can be edited by hand, so what is out of range is brought into it.</summary>
    public CrossfadeSettings? CrossfadeSettings => _settings.Get(NowPlayingSettings.Crossfade)
        ? new(
            TimeSpan.FromSeconds(Math.Clamp(_settings.Get(NowPlayingSettings.CrossfadePeriod), NowPlayingSettings.LeastCrossfadePeriod, NowPlayingSettings.MostCrossfadePeriod)),
            TimeSpan.FromSeconds(Math.Clamp(_settings.Get(NowPlayingSettings.CrossfadeFadeIn), 0, NowPlayingSettings.MostCrossfadeFadeIn)),
            _settings.Get(NowPlayingSettings.CrossfadeExceptAlbums),
            _settings.Get(NowPlayingSettings.CrossfadeWhenSkipping))
        : null;

    /// <summary>Turns crossfade on when it is off, and off when it is on.</summary>
    public void ToggleCrossfade() => _settings.Set(NowPlayingSettings.Crossfade, !_settings.Get(NowPlayingSettings.Crossfade));

    /// <summary>Changes how shuffle orders the list, as one change of the <b>Preferences</b>.</summary>
    public void SetShuffleSettings(ShuffleSettings value)
    {
        ArgumentNullException.ThrowIfNull(value);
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
        var next = _settings.Get(NowPlayingSettings.Repeat) switch
        {
            RepeatMode.Off => RepeatMode.All,
            RepeatMode.All => RepeatMode.One,
            _ => RepeatMode.Off,
        };
        _settings.Set(NowPlayingSettings.Repeat, next);
    }

    /// <summary>Turns shuffle on when it is off, and off when it is on.</summary>
    public void ToggleShuffle() => _settings.Set(NowPlayingSettings.Shuffle, !_settings.Get(NowPlayingSettings.Shuffle));

    public void Dispose() => _follower.Dispose();
}
