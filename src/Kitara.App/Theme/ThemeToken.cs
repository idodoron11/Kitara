using Avalonia.Media;

namespace Kitara.App.Theme;

/// <summary>A colour column of a skin table (one row per skin element).</summary>
public enum SkinColumn
{
    Bg,
    Bg2,
    Fg,
    Fg2,
    Bdr,
}

/// <summary>The skin table row (element and column) a token's colour comes from.</summary>
public readonly record struct SkinRow(string Element, SkinColumn Column);

/// <summary>
/// One theme token: a brush resource key, its colour, the skin row it comes from, and the reason
/// when it has no row or differs from it.
/// </summary>
public sealed record ThemeToken(string Key, Color Color, SkinRow? Row, string? Reason = null);
