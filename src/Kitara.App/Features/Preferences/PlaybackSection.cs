using Avalonia.Controls;
using Avalonia.Media;
using Kitara.App.Controls.TrackList;
using Kitara.App.Features.NowPlaying;
using Kitara.App.Localisation;
using Kitara.Settings;

namespace Kitara.App.Features.Preferences;

/// <summary>Now Playing, last: whether playback follows the cursor, and how the playing <b>Track</b> is set off. A change applies at once.</summary>
public sealed class PlaybackSection() : PreferencesSection(PreferencesTab.NowPlaying)
{
    public override Control Build(PreferencesEdit edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        return new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = Strings.PlaybackHeader, FontWeight = FontWeight.SemiBold },
                Check(edit, NowPlayingSettings.FollowCursor, Strings.PlaybackFollowsCursor, "FollowCursor"),
                Wrapped(Strings.HighlightInPlayingTracksLabel),
                Radios(edit, NowPlayingSettings.HighlightInPlayingTracks, HighlightChoices("PlayingTracks"), TextOf, "PlayingTracksHighlight"),
                Wrapped(Strings.HighlightInMainPanelLabel),
                Radios(edit, NowPlayingSettings.HighlightInMainPanel, HighlightChoices("MainPanel"), TextOf, "MainPanelHighlight"),
            },
        };
    }

    private static IEnumerable<(PlayingHighlight, string)> HighlightChoices(string panel) =>
        Enum.GetValues<PlayingHighlight>().Select(highlight => (highlight, $"{panel}Highlight{highlight}"));

    private static string TextOf(PlayingHighlight highlight) => highlight switch
    {
        PlayingHighlight.SelectRow => Strings.HighlightSelectTrack,
        PlayingHighlight.ColourText => Strings.HighlightColourText,
        _ => Strings.HighlightNone,
    };
}
