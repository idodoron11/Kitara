using System.Globalization;
using Avalonia;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace Kitara.App.Controls.TrackList;

/// <summary>
/// Draws cell text as glyph runs (Track list prototype V2): a string is shaped once per width with
/// Avalonia's shaper (kerning kept), trimmed with an ellipsis to the cell like
/// <see cref="TextTrimming.CharacterEllipsis"/>, and cached. A run carries no brush or position, so
/// one cached run serves every row, colour and place. UI-thread-only.
/// </summary>
/// <remarks>
/// Milestone 02's first cut shapes whole strings with the list's typeface only; ticket 12 adds V2's
/// per-word shape cache, the two-generation cache and the fallback for scripts the typeface lacks.
/// </remarks>
internal sealed class CellText
{
    private const int CacheLimit = 20_000;

    private readonly Dictionary<(string Text, int Width), Run> cache = [];
    private readonly GlyphTypeface glyphTypeface;
    private readonly double size;
    private readonly double baseline;
    private readonly ushort ellipsisGlyph;
    private readonly double ellipsisAdvance;

    public CellText(Typeface typeface, double size)
    {
        glyphTypeface = typeface.GlyphTypeface;
        this.size = size;
        var metrics = glyphTypeface.Metrics;
        var scale = size / metrics.DesignEmHeight;
        baseline = -metrics.Ascent * scale;
        LineHeight = metrics.LineSpacing * scale;
        if (!TryGlyph('…', out ellipsisGlyph, out var advance)) TryGlyph('.', out ellipsisGlyph, out advance);
        ellipsisAdvance = advance * scale;
    }

    /// <summary>The height of one line of text.</summary>
    public double LineHeight { get; }

    /// <summary>Draws <paramref name="text"/> in <paramref name="cell"/>, centred vertically, trimmed to its width.</summary>
    public void Draw(DrawingContext context, IBrush brush, string text, Rect cell, HorizontalAlignment alignment)
    {
        if (text.Length == 0 || cell.Width < 1) return;
        var run = Get(text, (int)cell.Width);
        var x = alignment == HorizontalAlignment.Right ? cell.Right - run.Width : cell.X;
        using (context.PushTransform(Matrix.CreateTranslation(x, cell.Y + (cell.Height - LineHeight) / 2)))
        {
            context.DrawGlyphRun(brush, run.Glyphs);
        }
    }

    private Run Get(string text, int width)
    {
        if (cache.TryGetValue((text, width), out var run)) return run;
        if (cache.Count >= CacheLimit) cache.Clear();
        run = Shape(text, width);
        cache[(text, width)] = run;
        return run;
    }

    private Run Shape(string text, int maxWidth)
    {
        using var shaped = TextShaper.Current.ShapeText(
            text.AsMemory(),
            new TextShaperOptions(glyphTypeface, size, 0, CultureInfo.CurrentCulture));
        var glyphs = new List<GlyphInfo>(shaped.Length + 1);
        double width = 0;
        for (var i = 0; i < shaped.Length; i++)
        {
            var glyph = shaped[i];
            glyphs.Add(glyph);
            width += glyph.GlyphAdvance;
        }

        if (width > maxWidth)
        {
            // Keep whole glyphs while they fit with the ellipsis after them.
            double kept = 0;
            var count = 0;
            while (count < glyphs.Count && kept + glyphs[count].GlyphAdvance + ellipsisAdvance <= maxWidth)
            {
                kept += glyphs[count++].GlyphAdvance;
            }

            var cluster = count < glyphs.Count ? glyphs[count].GlyphCluster : text.Length;
            glyphs.RemoveRange(count, glyphs.Count - count);
            glyphs.Add(new GlyphInfo(ellipsisGlyph, cluster, ellipsisAdvance));
            width = kept + ellipsisAdvance;
        }

        return new Run(new GlyphRun(glyphTypeface, size, text.AsMemory(), glyphs, new Point(0, baseline)), width);
    }

    private bool TryGlyph(char character, out ushort glyph, out ushort advance)
    {
        advance = 0;
        return glyphTypeface.CharacterToGlyphMap.TryGetGlyph(character, out glyph)
            && glyph != 0
            && glyphTypeface.TryGetHorizontalGlyphAdvance(glyph, out advance);
    }

    private readonly record struct Run(GlyphRun Glyphs, double Width);
}
