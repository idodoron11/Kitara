using System.Text.Json.Serialization;
using Kitara.App.Controls.TrackList;
using Kitara.Audio;
using Kitara.Playback;
using Kitara.Settings;

namespace Kitara.App.Features.NowPlaying;

/// <summary>The <b>Preferences</b> of the <b>Now Playing list</b> and of how it plays.</summary>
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

    /// <summary>The settings that together say how shuffle orders the list; see <see cref="NowPlayingPreferences.ShuffleSettings"/>.</summary>
    public static readonly IReadOnlyList<Setting> AllShuffleSettings = [ShuffleBy, ShuffleAlbumTracks, ShuffleMode, ShuffleSameArtistBias];

    /// <summary>How many <b>Played entries</b> the list keeps before the playing one; 0 keeps them all. <b>Default</b>: 0.</summary>
    public static readonly Setting<int> KeepPlayed =
        Setting.Preference("nowPlaying.keepPlayed", 0, NowPlayingJson.Default.Int32, PreferencesTab.NowPlaying);

    /// <summary>The <b>Track</b> the user selects in the main panel plays next. <b>Default</b>: off.</summary>
    public static readonly Setting<bool> FollowCursor =
        Setting.Preference("nowPlaying.followCursor", false, NowPlayingJson.Default.Boolean, PreferencesTab.NowPlaying);

    /// <summary>The device to play on, as it was when it was chosen; see <see cref="UsableDevice"/>. <b>Default</b>: null, the one the system says.</summary>
    public static readonly Setting<AudioDevice?> OutputDevice =
        Setting.Preference<AudioDevice?>("player.output.device", null, NowPlayingJson.Default.AudioDevice!, PreferencesTab.Player);

    /// <summary>The saved device, or null for the default one. The settings file can be edited by hand, so half a device is none.</summary>
    public static AudioDevice? UsableDevice(AudioDevice? saved) => saved is { Id: not null, Name: not null } ? saved : null;

    /// <summary>How that device is opened. <b>Default</b>: shared. Kept but without effect on a system that doesn't offer <b>exclusive mode</b>.</summary>
    public static readonly Setting<OutputMode> OutputMode =
        Setting.Preference("player.output.mode", NowPlaying.OutputMode.Shared, NowPlayingJson.Default.OutputMode, PreferencesTab.Player);

    /// <summary>The sample rate, in Hz, to send <b>Tracks</b> at in <b>exclusive mode</b>: one of <see cref="ResampleRates"/>. <b>Default</b>: 0, each at its own.</summary>
    public static readonly Setting<int> ResampleTo =
        Setting.Preference("player.output.resampleTo", 0, NowPlayingJson.Default.Int32, PreferencesTab.Player);

    /// <summary>Whether only Tracks with a higher rate than that are resampled. <b>Default</b>: no.</summary>
    public static readonly Setting<bool> ResampleOnlyHigher =
        Setting.Preference("player.output.resampleOnlyHigher", false, NowPlayingJson.Default.Boolean, PreferencesTab.Player);

    /// <summary>What <see cref="ResampleTo"/> can be, beside 0. The settings file can be edited by hand, so any other is 0 too.</summary>
    public static readonly IReadOnlyList<int> ResampleRates = [44100, 48000, 96000, 192000];

    /// <summary>The settings that together say where and how the sound leaves the computer; see <see cref="OutputIn"/>.</summary>
    public static readonly IReadOnlyList<Setting> AllOutputSettings = [OutputDevice, OutputMode, ResampleTo, ResampleOnlyHigher];

    /// <summary>The device to play on, null for the default one, whether it is opened exclusively, and the rate for that, null for each Track's own.</summary>
    public static (AudioDevice? Device, bool IsExclusive, FixedRate? FixedRate) OutputIn(ISettingsStore settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var rate = settings.Get(ResampleTo);
        return (UsableDevice(settings.Get(OutputDevice)), settings.Get(OutputMode) == NowPlaying.OutputMode.Exclusive,
            ResampleRates.Contains(rate) ? new FixedRate(rate, settings.Get(ResampleOnlyHigher)) : null);
    }

    /// <summary>Whether <b>Tracks</b> are read further ahead than usual, for a disk or network that is slow at times. <b>Default</b>: no, about a second.</summary>
    public static readonly Setting<bool> LargerBuffer =
        Setting.Preference("player.output.largerBuffer", false, NowPlayingJson.Default.Boolean, PreferencesTab.Player);

    /// <summary>How far then, in seconds. <b>Default</b>: 10.</summary>
    public static readonly Setting<double> LargerBufferLength =
        Setting.Preference("player.output.largerBufferLength", 10.0, NowPlayingJson.Default.Double, PreferencesTab.Player);

    /// <summary>What <see cref="LargerBufferLength"/> can be, in seconds.</summary>
    public const double LeastLargerBuffer = 2, MostLargerBuffer = 30;

    /// <summary>The settings that together say how far ahead <b>Tracks</b> are read; see <see cref="BufferLengthIn"/>.</summary>
    public static readonly IReadOnlyList<Setting> AllBufferSettings = [LargerBuffer, LargerBufferLength];

    /// <summary>How far ahead <b>Tracks</b> are read. The settings file can be edited by hand, so what is out of range is brought into it.</summary>
    public static TimeSpan BufferLengthIn(ISettingsStore settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.Get(LargerBuffer)
            ? TimeSpan.FromSeconds(Math.Clamp(settings.Get(LargerBufferLength), LeastLargerBuffer, MostLargerBuffer))
            : BufferLengths.Normal;
    }

    /// <summary>Whether pause, stop and a skip fade the sound out over half a second, and resume fades it in. <b>Default</b>: yes.</summary>
    public static readonly Setting<bool> SmoothFades =
        Setting.Preference("player.smoothFades", true, NowPlayingJson.Default.Boolean, PreferencesTab.Player);

    /// <summary>Whether a <b>Track</b> that starts by itself overlaps the end of the one before. <b>Default</b>: no.</summary>
    public static readonly Setting<bool> Crossfade =
        Setting.Preference("player.crossfade", false, NowPlayingJson.Default.Boolean, PreferencesTab.Player);

    /// <summary>How long they overlap, in seconds. <b>Default</b>: 5.</summary>
    public static readonly Setting<double> CrossfadePeriod =
        Setting.Preference("player.crossfadePeriod", 5.0, NowPlayingJson.Default.Double, PreferencesTab.Player);

    /// <summary>How long the new Track takes to full volume then, in seconds. <b>Default</b>: 0.5.</summary>
    public static readonly Setting<double> CrossfadeFadeIn =
        Setting.Preference("player.crossfadeFadeIn", 0.5, NowPlayingJson.Default.Double, PreferencesTab.Player);

    /// <summary>Whether consecutive Tracks of an album follow each other without a gap instead. <b>Default</b>: yes.</summary>
    public static readonly Setting<bool> CrossfadeExceptAlbums =
        Setting.Preference("player.crossfadeExceptAlbums", true, NowPlayingJson.Default.Boolean, PreferencesTab.Player);

    /// <summary>Whether a Track that the user starts overlaps the one that plays too. <b>Default</b>: no.</summary>
    public static readonly Setting<bool> CrossfadeWhenSkipping =
        Setting.Preference("player.crossfadeWhenSkipping", false, NowPlayingJson.Default.Boolean, PreferencesTab.Player);

    /// <summary>What <see cref="CrossfadePeriod"/> and <see cref="CrossfadeFadeIn"/> can be, in seconds.</summary>
    public const double LeastCrossfadePeriod = 1, MostCrossfadePeriod = 30, MostCrossfadeFadeIn = 10;

    /// <summary>The settings that together say how Tracks overlap; see <see cref="NowPlayingPreferences.CrossfadeSettings"/>.</summary>
    public static readonly IReadOnlyList<Setting> AllCrossfadeSettings = [Crossfade, CrossfadePeriod, CrossfadeFadeIn, CrossfadeExceptAlbums, CrossfadeWhenSkipping];

    /// <summary>How the Playing Tracks <b>Panel</b> sets off the playing <b>Entry</b>. <b>Default</b>: not at all.</summary>
    public static readonly Setting<PlayingHighlight> HighlightInPlayingTracks =
        Setting.Preference("nowPlaying.highlight.playingTracks", PlayingHighlight.None, NowPlayingJson.Default.PlayingHighlight, PreferencesTab.NowPlaying);

    /// <summary>How the main panel sets off the playing <b>Track</b>. <b>Default</b>: not at all.</summary>
    public static readonly Setting<PlayingHighlight> HighlightInMainPanel =
        Setting.Preference("nowPlaying.highlight.mainPanel", PlayingHighlight.None, NowPlayingJson.Default.PlayingHighlight, PreferencesTab.NowPlaying);
}

/// <summary>How Kitara opens the output device.</summary>
public enum OutputMode
{
    /// <summary>With the other programs, at the rate the system has set.</summary>
    Shared,

    /// <summary>For Kitara alone, at the rate of the <b>Track</b> or the one that the user has set: <b>exclusive mode</b>.</summary>
    Exclusive,
}

/// <summary>The source-generated serialisers of the Now Playing settings (no reflection).</summary>
[JsonSourceGenerationOptions(UseStringEnumConverter = true)]
[JsonSerializable(typeof(RepeatMode))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(double))]
[JsonSerializable(typeof(ShuffleMode))]
[JsonSerializable(typeof(ShuffleBy))]
[JsonSerializable(typeof(PlayingHighlight))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(AudioDevice))]
[JsonSerializable(typeof(OutputMode))]
internal sealed partial class NowPlayingJson : JsonSerializerContext;
