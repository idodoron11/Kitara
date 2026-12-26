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
}

/// <summary>The source-generated serialisers of the Now Playing settings (no reflection).</summary>
[JsonSourceGenerationOptions(UseStringEnumConverter = true)]
[JsonSerializable(typeof(RepeatMode))]
internal sealed partial class NowPlayingJson : JsonSerializerContext;
