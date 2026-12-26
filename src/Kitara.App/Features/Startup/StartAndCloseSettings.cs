using System.Text.Json.Serialization;
using Kitara.Playback;
using Kitara.Settings;

namespace Kitara.App.Features.Startup;

/// <summary>The <b>Preferences</b> for what Kitara does as it starts and as it closes.</summary>
public static class StartAndCloseSettings
{
    /// <summary>Whether playback goes on at start-up as it was at exit, on Player; it wins over <see cref="ResumePosition"/>. <b>Default</b>: no.</summary>
    public static readonly Setting<bool> ResumePlayback =
        Setting.Preference("player.startup.resumePlayback", false, StartAndCloseJson.Default.Boolean, PreferencesTab.Player);

    /// <summary>Whether the last <b>Entry</b> opens paused where it was at start-up, on Player. <b>Default</b>: no.</summary>
    public static readonly Setting<bool> ResumePosition =
        Setting.Preference("player.startup.resumePosition", false, StartAndCloseJson.Default.Boolean, PreferencesTab.Player);

    /// <summary>Whether Kitara starts with an empty <b>Now Playing list</b>, on Now Playing; it wins over both resume choices. <b>Default</b>: no.</summary>
    public static readonly Setting<bool> ClearListOnRestart =
        Setting.Preference("nowPlaying.clearOnRestart", false, StartAndCloseJson.Default.Boolean, PreferencesTab.NowPlaying);

    /// <summary>Whether closing Kitara asks first while an <b>Entry</b> plays, on General. <b>Default</b>: no.</summary>
    public static readonly Setting<bool> ConfirmCloseWhilePlaying =
        Setting.Preference("general.confirmCloseWhilePlaying", false, StartAndCloseJson.Default.Boolean, PreferencesTab.General);

    /// <summary>What Now Playing does at start-up, from the three <b>Preferences</b> about it.</summary>
    public static StartUpMode StartUpModeOf(ISettingsStore settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.Get(ClearListOnRestart) ? StartUpMode.ClearList
            : settings.Get(ResumePlayback) ? StartUpMode.ResumePlayback
            : settings.Get(ResumePosition) ? StartUpMode.ResumePosition
            : StartUpMode.DoNothing;
    }
}

/// <summary>The source-generated serialiser of these settings (no reflection).</summary>
[JsonSerializable(typeof(bool))]
internal sealed partial class StartAndCloseJson : JsonSerializerContext;
