using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace Kitara.App.Theme;

/// <summary>A colour column of the factory skin table (one row per skin element).</summary>
public enum SkinColumn
{
    Bg,
    Bg2,
    Fg,
    Fg2,
    Bdr,
}

/// <summary>The factory skin table row (element and column) a token's colour comes from.</summary>
public readonly record struct SkinRow(string Element, SkinColumn Column);

/// <summary>
/// One theme token: a brush resource key, its colour, the skin row it comes from, and the reason
/// when it has no row or differs from it.
/// </summary>
public sealed record ThemeToken(string Key, Color Color, SkinRow? Row, string? Reason = null);

/// <summary>
/// Kitara Light: the light theme, the only theme in milestone 01
/// (Kitara Dark and theme switching come with milestone 03). Tokens are
/// brush resources (<c>K.*</c>) in the application's <see cref="ThemeVariant.Light"/> theme
/// dictionary; the window content sits in a theme scope set to Light, while the window itself is
/// always Dark so the OS-drawn caption buttons stay light on the dark caption bar.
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
