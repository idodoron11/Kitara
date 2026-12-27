using System.Text.Json.Serialization;
using Kitara.Settings;

namespace Kitara.App.Features.NowPlaying;

/// <summary>What double-clicking a <b>Track</b> in the track list does; each runs a <b>Command</b>.</summary>
public enum DoubleClickAction
{
    PlayNow,
    QueueNext,
    QueueLast,
    PlayShuffled,
}

/// <summary>What Play Now plays. With several <b>Tracks</b> selected, each but <see cref="QueueNextAndPlay"/> plays only those.</summary>
public enum PlayNowAction
{
    /// <summary>Replaces the <b>Now Playing list</b> with the whole view and starts the selected Track.</summary>
    PlayAll,

    /// <summary>Replaces the list with the selected Tracks and starts the first.</summary>
    PlaySelected,

    /// <summary>Queues the selected Tracks next and starts the first.</summary>
    QueueNextAndPlay,

    /// <summary>Replaces the list with the selected Track's album and starts the Track.</summary>
    PlayAlbum,
}

/// <summary>The <b>Preferences</b> about playing and queueing what the track list has selected, on Now Playing.</summary>
public static class PlayActionSettings
{
    /// <summary>What a double-click does unless something plays (so also while paused). <b>Default</b>: Play Now.</summary>
    public static readonly Setting<DoubleClickAction> DoubleClickWhenStopped =
        Setting.Preference("nowPlaying.doubleClick.whenStopped", DoubleClickAction.PlayNow, PlayActionJson.Default.DoubleClickAction, PreferencesTab.NowPlaying);

    /// <summary>What a double-click does while something plays. <b>Default</b>: Play Now.</summary>
    public static readonly Setting<DoubleClickAction> DoubleClickWhenPlaying =
        Setting.Preference("nowPlaying.doubleClick.whenPlaying", DoubleClickAction.PlayNow, PlayActionJson.Default.DoubleClickAction, PreferencesTab.NowPlaying);

    /// <summary>What Play Now plays. <b>Default</b>: the whole view.</summary>
    public static readonly Setting<PlayNowAction> PlayNow =
        Setting.Preference("nowPlaying.playNowAction", PlayNowAction.PlayAll, PlayActionJson.Default.PlayNowAction, PreferencesTab.NowPlaying);
}

/// <summary>The source-generated serialisers of these settings (no reflection).</summary>
[JsonSourceGenerationOptions(UseStringEnumConverter = true)]
[JsonSerializable(typeof(DoubleClickAction))]
[JsonSerializable(typeof(PlayNowAction))]
internal sealed partial class PlayActionJson : JsonSerializerContext;
