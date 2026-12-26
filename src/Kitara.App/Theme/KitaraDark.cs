using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace Kitara.App.Theme;

/// <summary>
/// Kitara Dark: the dark theme, from the DarkCYAN skin. Near-black frame and player bar, dark grey
/// content, light grey text and a fixed cyan accent (<c>#1BA1E2</c>) for the selection, the message
/// bar, the progress fill and the hovered player controls. DarkCYAN draws its player bar from
/// bitmaps; Kitara draws the same bar as flat shapes in the colours of the skin's flat player rows.
/// Tokens are the same brush resources (<c>K.*</c>) as Kitara Light's, in the application's
/// <see cref="ThemeVariant.Dark"/> theme dictionary.
/// </summary>
public static class KitaraDark
{
    /// <summary>The accent: selection, highlight and progress.</summary>
    public static Color Accent { get; } = Color.Parse("#1BA1E2");

    private static ThemeToken Token(string key, string color, string element, SkinColumn column, string? reason = null) =>
        new(key, Color.Parse(color), new SkinRow(element, column), reason);

    public static IReadOnlyList<ThemeToken> Tokens { get; } =
    [
        // The frame. The skin has no caption bar row of its own; its caption bar buttons sit on the
        // caption bar's colour.
        Token("K.Caption", "#141414", "CaptionBar.CommandButtonOverride", SkinColumn.Bg),
        Token("K.ContentBg", "#292929", "ApplicationBackColour", SkinColumn.Bg),
        Token("K.ContentFg", "#B6B6B6", "Content[TrackDetail].Body.Default", SkinColumn.Fg),
        // The skin's one hash-named row: secondary text, as its panels' second lines show it.
        Token("K.ContentFg2", "#787878", "1025668738", SkinColumn.Fg),
        Token("K.MenuButton", "#DCDCDC", "MenuButton.Default", SkinColumn.Fg),
        // The header bar's command buttons: the skin's buttons on the caption bar, which share its
        // colour. The dim header control colour draws the separators and a button under the pointer.
        Token("K.HeaderButtonBg", "#141414", "CaptionBar.CommandButtonOverride", SkinColumn.Bg),
        Token("K.HeaderButtonFg", "#EBEBEB", "CaptionBar.CommandButtonOverride", SkinColumn.Fg),
        Token("K.HeaderButtonHoverBg", "#373737", "CaptionBar.HeaderControl.Disabled", SkinColumn.Fg),
        Token("K.HeaderSeparator", "#373737", "CaptionBar.HeaderControl.Disabled", SkinColumn.Fg),

        // The track list: the Track details content rows.
        Token("K.ListBg", "#292929", "Content[TrackDetail].Body.Default", SkinColumn.Bg),
        Token("K.ListFg", "#B6B6B6", "Content[TrackDetail].Body.Default", SkinColumn.Fg),
        Token("K.ListAltBg", "#2C2C2C", "Content[TrackDetail].ListAlternating.Default", SkinColumn.Bg),
        Token("K.ListHeaderBg", "#292929", "Content[TrackDetail].Body.ListHeader", SkinColumn.Bg),
        Token("K.ListHeaderBorder", "#292929", "Content[TrackDetail].Body.ListHeader", SkinColumn.Bdr),
        Token("K.ListHeaderFg", "#6E6E6E", "Content[TrackDetail].Header", SkinColumn.Fg),
        Token("K.ListSelectionBg", "#1BA1E2", "Content[TrackDetail].Body.Highlight", SkinColumn.Bg),
        Token("K.ListSelectionFg", "#F5F5F5", "Content[TrackDetail].Body.Highlight", SkinColumn.Fg),
        Token("K.ListHoverBg", "#3C3C3C", "Content[TrackDetail].Body.Lowlight", SkinColumn.Bg),
        Token("K.ListStar", "#B6B6B6", "Panel.StarRating.Default", SkinColumn.Fg),
        Token("K.ListStarEmpty", "#414141", "Panel.StarRating.Default", SkinColumn.Fg2),

        // A panel at the side: its header, its rows and the line between it and the content.
        Token("K.PanelHeaderBg", "#202020", "HeaderBar", SkinColumn.Bg),
        Token("K.PanelHeaderFg", "#C8C8C8", "HeaderBar", SkinColumn.Fg),
        Token("K.PanelBorder", "#292929", "Panel.Body.Default", SkinColumn.Bdr),
        Token("K.PanelListBg", "#252525", "NowPlayingList[TrackDetail].Default", SkinColumn.Bg),
        Token("K.PanelListFg", "#B6B6B6", "NowPlayingList[TrackDetail].Default", SkinColumn.Fg),
        Token("K.PanelListSelectionBg", "#1BA1E2", "NowPlayingList[TrackDetail].Highlight", SkinColumn.Bg),
        Token("K.PanelListSelectionFg", "#F5F5F5", "NowPlayingList[TrackDetail].Highlight", SkinColumn.Fg),
        Token("K.PanelListHoverBg", "#363636", "NowPlayingList[TrackDetail].Lowlight", SkinColumn.Bg),
        // The playing row's text, when the user wants it coloured.
        Token("K.PlayingFg", "#1BA1E2", "PlayerFlat.ProgressBar", SkinColumn.Fg),

        // The non-modal message bar: the highlighted panel body, which has no border colour; the
        // border takes the bar's own colour.
        Token("K.MessageBg", "#1BA1E2", "Panel.Body.Highlight", SkinColumn.Bg),
        Token("K.MessageFg", "#141414", "Panel.Body.Highlight", SkinColumn.Fg,
            "The row's near-white text on the cyan bar is 2.7:1, under the 4.5:1 body text needs; the skin's near-black (its caption and player bar) reads at 6.3:1."),
        Token("K.MessageBorder", "#1BA1E2", "Panel.Body.Highlight", SkinColumn.Bg),

        // The Preferences dialog. The skin has no Preferences panel row; the panel body rows.
        Token("K.PreferencesBg", "#252525", "Panel.Body.Default", SkinColumn.Bg),
        Token("K.PreferencesBorder", "#292929", "Panel.Body.Default", SkinColumn.Bdr),

        // The player bar, flat: the PlayerFlat rows. The skin's flat bar has no separate border or
        // track rows; the border is the bar's own border colour and the track is the progress
        // bar's background.
        Token("K.PlayerBg", "#141414", "PlayerFlat.Background", SkinColumn.Bg),
        Token("K.PlayerBorder", "#141414", "PlayerFlat.Background", SkinColumn.Bdr),
        Token("K.PlayerDisplay", "#141414", "PlayerFlat.DisplayPanel", SkinColumn.Bg),
        Token("K.PlayerDisplayFg", "#E6E6E6", "PlayerFlat.DisplayPanel", SkinColumn.Fg),
        Token("K.PlayerControl", "#E6E6E6", "PlayerFlat.Control.Default", SkinColumn.Fg),
        Token("K.PlayerControlDisabled", "#5F5F5F", "PlayerFlat.Control.Disabled", SkinColumn.Fg),
        Token("K.PlayerControlHighlight", "#1BA1E2", "PlayerFlat.Control.Highlight", SkinColumn.Fg),
        Token("K.PlayerTrack", "#555555", "PlayerFlat.ProgressBar", SkinColumn.Bg),
        Token("K.PlayerFill", "#1BA1E2", "PlayerFlat.ProgressBar", SkinColumn.Fg),
    ];

    /// <summary>The Kitara Dark theme dictionary: one solid brush per token.</summary>
    public static ResourceDictionary CreateDictionary()
    {
        var dictionary = new ResourceDictionary();
        foreach (var token in Tokens) dictionary[token.Key] = new SolidColorBrush(token.Color);
        return dictionary;
    }
}
