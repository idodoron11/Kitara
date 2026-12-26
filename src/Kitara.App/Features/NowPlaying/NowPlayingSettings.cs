using System.Text.Json.Serialization;
using Kitara.Playback;
using Kitara.Settings;

namespace Kitara.App.Features.NowPlaying;

/// <summary>The <b>Preferences</b> of the <b>Now Playing list</b>.</summary>
public static class NowPlayingSettings
{
    /// <summary>What plays when a <b>Track</b> or the list ends. <b>Default</b>: off.</summary>
    public static readonly Setting<RepeatMode> Repeat =
        Setting.Preference("nowPlaying.repeat", RepeatMode.Off, NowPlayingJson.Default.RepeatMode, PreferencesTab.NowPlaying);

    /// <summary>Whether the list plays in random order. <b>Default</b>: off.</summary>
    public static readonly Setting<bool> Shuffle =
        Setting.Preference("nowPlaying.shuffle", false, NowPlayingJson.Default.Boolean, PreferencesTab.NowPlaying);

    /// <summary>What shuffle prefers to pick. <b>Default</b>: nothing, it is random.</summary>
    public static readonly Setting<ShuffleMode> ShuffleMode =
        Setting.Preference("nowPlaying.shuffleMode", Playback.ShuffleMode.Random, NowPlayingJson.Default.ShuffleMode, PreferencesTab.NowPlaying);

    /// <summary>With the artist mode: from -1, another artist each time, to 1, the same one. <b>Default</b>: 0, the middle.</summary>
    public static readonly Setting<double> ShuffleSameArtistBias =
        Setting.Preference("nowPlaying.shuffleSameArtistBias", 0.0, NowPlayingJson.Default.Double, PreferencesTab.NowPlaying);

    /// <summary>What shuffle picks. <b>Default</b>: single <b>Tracks</b>.</summary>
    public static readonly Setting<ShuffleBy> ShuffleBy =
        Setting.Preference("nowPlaying.shuffleBy", Playback.ShuffleBy.Track, NowPlayingJson.Default.ShuffleBy, PreferencesTab.NowPlaying);

    /// <summary>Whether albums picked whole play their Tracks in random order. <b>Default</b>: off.</summary>
    public static readonly Setting<bool> ShuffleAlbumTracks =
        Setting.Preference("nowPlaying.shuffleAlbumTracks", false, NowPlayingJson.Default.Boolean, PreferencesTab.NowPlaying);
}

/// <summary>The source-generated serialisers of the Now Playing settings (no reflection).</summary>
[JsonSourceGenerationOptions(UseStringEnumConverter = true)]
[JsonSerializable(typeof(RepeatMode))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(double))]
[JsonSerializable(typeof(ShuffleMode))]
[JsonSerializable(typeof(ShuffleBy))]
internal sealed partial class NowPlayingJson : JsonSerializerContext;
