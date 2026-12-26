using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace Kitara.App.Theme;

/// <summary>
/// Kitara Light: the light theme, from the factory skin, and the <b>Default</b>. Tokens are brush
/// resources (<c>K.*</c>) in the application's <see cref="ThemeVariant.Light"/> theme dictionary;
/// Kitara Dark defines the same tokens in the Dark one. The window content sits in a theme scope
/// set to the active <b>Theme</b>'s variant, while the window itself is always Dark so the OS-drawn
/// caption buttons stay light on the dark caption bar.
/// </summary>
public static class KitaraLight
{
    private static ThemeToken Token(string key, string color, string element, SkinColumn column) =>
        new(key, Color.Parse(color), new SkinRow(element, column));

    public static IReadOnlyList<ThemeToken> Tokens { get; } =
    [
        // The frame.
        // The caption bar's row has no name in any shipped skin (it stays a hash); it was identified
        // as the caption bar by its colour in the reference screenshots.
        Token("K.Caption", "#3C3C3C", "42662102", SkinColumn.Bg),
        Token("K.ContentBg", "#FFFFFF", "ApplicationBackColour", SkinColumn.Bg),
        Token("K.ContentFg", "#000000", "Content[TrackDetail].Body.Default", SkinColumn.Fg),
        // A hash-named row: the secondary text colour in the reference screenshots (the hint's second line).
        Token("K.ContentFg2", "#A0A0A0", "57201746", SkinColumn.Fg),
        // The main menu button's glyph, drawn on the dark caption row.
        Token("K.MenuButton", "#E1E1E1", "MenuButton.Default", SkinColumn.Fg),
        // The header bar's command buttons: the skin's buttons on the caption bar. The dim header
        // control colour draws the separators and a button under the pointer.
        Token("K.HeaderButtonBg", "#555555", "CaptionBar.CommandButtonOverride", SkinColumn.Bg),
        Token("K.HeaderButtonFg", "#D2D2D2", "CaptionBar.CommandButtonOverride", SkinColumn.Fg),
        Token("K.HeaderButtonHoverBg", "#696969", "CaptionBar.HeaderControl.Disabled", SkinColumn.Fg),
        Token("K.HeaderSeparator", "#696969", "CaptionBar.HeaderControl.Disabled", SkinColumn.Fg),

        // The track list: the Track details content rows.
        Token("K.ListBg", "#FFFFFF", "Content[TrackDetail].Body.Default", SkinColumn.Bg),
        Token("K.ListFg", "#000000", "Content[TrackDetail].Body.Default", SkinColumn.Fg),
        Token("K.ListAltBg", "#F9F9F9", "Content[TrackDetail].ListAlternating.Default", SkinColumn.Bg),
        Token("K.ListHeaderBg", "#F8F8F8", "Content[TrackDetail].Body.ListHeader", SkinColumn.Bg),
        Token("K.ListHeaderBorder", "#E1E1E1", "Content[TrackDetail].Body.ListHeader", SkinColumn.Bdr),
        Token("K.ListHeaderFg", "#000000", "Content[TrackDetail].Header", SkinColumn.Fg),
        Token("K.ListSelectionBg", "#F5ECAC", "Content[TrackDetail].Body.Highlight", SkinColumn.Bg),
        Token("K.ListSelectionFg", "#000000", "Content[TrackDetail].Body.Highlight", SkinColumn.Fg),
        Token("K.ListHoverBg", "#E8E8E8", "Content[TrackDetail].Body.Lowlight", SkinColumn.Bg),
        // The factory skin has no star row for the track list; the panel's star rating colours.
        Token("K.ListStar", "#646464", "Panel.StarRating.Default", SkinColumn.Fg),
        Token("K.ListStarEmpty", "#C8C8C8", "Panel.StarRating.Default", SkinColumn.Fg2),

        // A panel at the side: its header, its rows and the line between it and the content.
        Token("K.PanelHeaderBg", "#FBFBFB", "HeaderBar", SkinColumn.Bg),
        Token("K.PanelHeaderFg", "#A0A0A0", "HeaderBar", SkinColumn.Fg),
        Token("K.PanelBorder", "#E1E1E1", "Panel.Body.Default", SkinColumn.Bdr),
        Token("K.PanelListBg", "#F8F8F8", "NowPlayingList[TrackDetail].Default", SkinColumn.Bg),
        Token("K.PanelListFg", "#000000", "NowPlayingList[TrackDetail].Default", SkinColumn.Fg),
        Token("K.PanelListSelectionBg", "#F5ECAC", "NowPlayingList[TrackDetail].Highlight", SkinColumn.Bg),
        Token("K.PanelListSelectionFg", "#000000", "NowPlayingList[TrackDetail].Highlight", SkinColumn.Fg),
        Token("K.PanelListHoverBg", "#E6E6E6", "NowPlayingList[TrackDetail].Lowlight", SkinColumn.Bg),
        // The playing row's text, when the user wants it coloured.
        new("K.PlayingFg", Color.Parse("#7A6200"), Row: null,
            "The skin has no accent for text; a dark shade of its yellow highlight, which reads at 5:1 and more on the lists' plain rows."),

        // The non-modal message bar: the highlighted panel body.
        Token("K.MessageBg", "#F5ECAC", "Panel.Body.Highlight", SkinColumn.Bg),
        Token("K.MessageFg", "#000000", "Panel.Body.Highlight", SkinColumn.Fg),
        Token("K.MessageBorder", "#E3D898", "Panel.Body.Highlight", SkinColumn.Bdr),

        // The Preferences dialog's background and the line above its buttons.
        Token("K.PreferencesBg", "#F1F1F1", "PreferencesPanel.Default", SkinColumn.Bg),
        Token("K.PreferencesBorder", "#E3E3E3", "PreferencesPanel.Default", SkinColumn.Bdr),

        // The player bar: the PlayerFlat rows.
        Token("K.PlayerBg", "#C8C8C8", "PlayerFlat.Background", SkinColumn.Bg),
        Token("K.PlayerBorder", "#BFBFBF", "PlayerFlat.BackgroundBorder", SkinColumn.Bdr),
        Token("K.PlayerDisplay", "#EBEBEB", "PlayerFlat.DisplayPanel", SkinColumn.Bg),
        Token("K.PlayerDisplayFg", "#000000", "PlayerFlat.DisplayPanel", SkinColumn.Fg),
        Token("K.PlayerControl", "#282828", "PlayerFlat.Control.Default", SkinColumn.Fg),
        Token("K.PlayerControlDisabled", "#787878", "PlayerFlat.Control.Disabled", SkinColumn.Fg),
        Token("K.PlayerControlHighlight", "#6E6E6E", "PlayerFlat.Control.Highlight", SkinColumn.Fg),
        Token("K.PlayerTrack", "#C1C1C1", "PlayerFlat.ProgressBarMiddle", SkinColumn.Bg),
        Token("K.PlayerFill", "#646464", "PlayerFlat.ProgressBar", SkinColumn.Fg),
    ];

    /// <summary>The Kitara Light theme dictionary: one solid brush per token.</summary>
    public static ResourceDictionary CreateDictionary()
    {
        var dictionary = new ResourceDictionary();
        foreach (var token in Tokens) dictionary[token.Key] = new SolidColorBrush(token.Color);
        return dictionary;
    }
}
