using System.Collections;
using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace Kitara.App.Controls.TrackList;

/// <summary>
/// Glyph runs for cell text without a text layout (the word shape cache, so scrolling seldom shapes text),
/// one table per typeface. Each word (a run of characters between spaces) is shaped once by
/// Avalonia's shaper at the font's design size, kerning included, and kept as glyph ids, advances
/// and x offsets in design units, so one entry serves every size; a string is its cached words
/// joined by the table's spaces. Fonts the list uses have no kerning across a space.
/// </summary>
/// <remarks>
/// Covered: characters below U+2100 the typeface has (Latin, Greek, Cyrillic, punctuation) left to
/// right, and strings of only Hebrew letters and single inner spaces, right to left in the
/// typeface the shaper would pick for Hebrew (the list typeface itself, or its fallback). Anything
/// else (other scripts, marks, ligatures, mixed directions, characters the typeface lacks) gives no
/// run and the caller shapes the whole string. UI-thread-only.
/// </remarks>
internal sealed class GlyphTable
{
    /// <summary>How many words each of the word cache's two generations holds (about 190 bytes a word).</summary>
    private const int WordGeneration = 50_000;

    private const int Limit = 0x2100; // up to and including General Punctuation and the currency symbols

    private static readonly Dictionary<GlyphTypeface, GlyphTable> Tables = [];
    private static readonly ushort[] NotSimple = [];
    private static CellGlyph[] scratch = new CellGlyph[64];

    private readonly Typeface typeface;
    private readonly GlyphTypeface glyphTypeface;
    private readonly ushort[] glyphs = new ushort[Limit];
    private readonly ushort[] advances = new ushort[Limit];
    private readonly byte[] states = new byte[Limit]; // 0 not looked up, 1 simple, 2 needs shaping
    private readonly double designEm;
    private readonly bool hasEllipsis;
    private readonly ushort ellipsisGlyph;
    private readonly ushort ellipsisAdvance;
    private Dictionary<string, ushort[]> youngWords = new(StringComparer.Ordinal);
    private Dictionary<string, ushort[]> oldWords = new(StringComparer.Ordinal);
    private GlyphTable? hebrew;
    private bool hebrewLooked;

    private GlyphTable(Typeface typeface, GlyphTypeface glyphTypeface)
    {
        this.typeface = typeface;
        this.glyphTypeface = glyphTypeface;
        designEm = glyphTypeface.Metrics.DesignEmHeight;
        hasEllipsis = Simple('…', out ellipsisGlyph, out ellipsisAdvance);
    }

    /// <summary>How many words were shaped (cache misses), for diagnostics and tests.</summary>
    public static int WordShapings { get; private set; }

    /// <summary>The table of <paramref name="typeface"/>.</summary>
    public static GlyphTable For(Typeface typeface)
    {
        var glyphTypeface = typeface.GlyphTypeface;
        if (!Tables.TryGetValue(glyphTypeface, out var table)) Tables[glyphTypeface] = table = new GlyphTable(typeface, glyphTypeface);
        return table;
    }

    /// <summary>
    /// The glyphs for <paramref name="text"/> at <paramref name="size"/>, trimmed with an ellipsis to
    /// <paramref name="maxWidth"/> like <see cref="TextTrimming.CharacterEllipsis"/>, their baseline
    /// at <paramref name="baseline"/>; null when the string must be shaped whole.
    /// </summary>
    public CellRun? Build(string text, double size, int maxWidth, double baseline)
    {
        if (text.Length == 0) return null;
        if (!IsHebrewLetter(text[0])) return BuildRun(text, size, maxWidth, baseline, this, rightToLeft: false);
        return HebrewTable()?.BuildRun(text, size, maxWidth, baseline, this, rightToLeft: true);
    }

    private static bool IsHebrewLetter(char c) => c is >= '\u05D0' and <= '\u05EA';

    private GlyphTable? HebrewTable()
    {
        if (hebrewLooked) return hebrew;
        hebrewLooked = true;
        if (FontManager.Current.TryMatchCharacter(0x5D0, typeface.Style, typeface.Weight, typeface.Stretch, typeface.FontFamily, CultureInfo.CurrentCulture, out var fallback))
        {
            hebrew = For(fallback);
        }

        return hebrew;
    }

    /// <summary>
    /// Builds the run from this table's glyphs. <paramref name="primary"/> is the list typeface's
    /// table, which gives the spaces and the ellipsis, as the shaper would draw them; for Hebrew
    /// text (<paramref name="rightToLeft"/>) this table is the typeface the shaper picks for Hebrew,
    /// which is the primary one itself when it has Hebrew letters.
    /// </summary>
    private CellRun? BuildRun(string text, double size, int maxWidth, double baseline, GlyphTable primary, bool rightToLeft)
    {
        if (rightToLeft && text[^1] == ' ') return null;
        if (!primary.Simple(' ', out _, out var space)) return null;
        var scale = size / designEm;
        var primaryScale = size / primary.designEm;
        if (scratch.Length < text.Length + 1) scratch = new CellGlyph[text.Length * 2];
        if (!Fill(text, rightToLeft, scale, space, primaryScale, out var width)) return null;
        var count = text.Length;
        var trimmed = width > maxWidth;
        if (trimmed && !primary.hasEllipsis) return null;
        var ellipsis = primary.ellipsisAdvance * primaryScale;
        if (trimmed)
        {
            // Keep whole glyphs while they fit with the ellipsis after them; a space right before the
            // cut stays before the ellipsis, as the shaped path draws it.
            double kept = 0;
            count = 0;
            while (count < text.Length && kept + scratch[count].AdvanceIn(scale, primaryScale) + ellipsis <= maxWidth)
            {
                kept += scratch[count++].AdvanceIn(scale, primaryScale);
            }

            width = kept + ellipsis;
            if (!rightToLeft) scratch[count++] = new CellGlyph(ellipsisGlyph, ellipsisAdvance, 0, InListTypeface: true);
        }

        // One copy of the glyphs per cached run, 8 bytes a glyph (GlyphInfo takes 32).
        var glyphs = new CellGlyphs(scratch.AsSpan(0, count).ToArray(), scale, primaryScale, rightToLeft);
        var run = new GlyphRun(glyphTypeface, size, text.AsMemory(), glyphs, new Point(0, baseline));
        if (!rightToLeft) return new CellRun(run, null, width);

        // Right to left in a left-to-right list, the ellipsis (a neutral at the end of a
        // left-to-right paragraph) stays at the right end, in the list's typeface.
        var ellipsisRun = trimmed
            ? new GlyphRun(primary.glyphTypeface, size, "\u2026".AsMemory(), [new GlyphInfo(primary.ellipsisGlyph, 0, ellipsis)], new Point(width - ellipsis, baseline))
            : null;
        return new CellRun(run, ellipsisRun, width);
    }

    /// <summary>
    /// Fills the scratch array with <paramref name="text"/>'s glyphs in logical order, spaces
    /// <paramref name="space"/> design units of the list's typeface wide (scaled by
    /// <paramref name="listScale"/>); false when it needs whole-string shaping.
    /// </summary>
    private bool Fill(string text, bool rightToLeft, double scale, ushort space, double listScale, out double width)
    {
        width = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (!Allowed(text, i, rightToLeft) || !Simple(c, out var glyph, out _)) return false;
            if (c == ' ')
            {
                scratch[i] = new CellGlyph(glyph, space, 0, InListTypeface: true);
                width += space * listScale;
                continue;
            }

            var end = i + 1;
            var hasLetterOrDigit = char.IsLetterOrDigit(c);
            while (end < text.Length && text[end] != ' ')
            {
                if (!Allowed(text, end, rightToLeft) || !Simple(text[end], out _, out _)) return false;
                hasLetterOrDigit |= char.IsLetterOrDigit(text[end]);
                end++;
            }

            // A word of punctuation alone ("–", "-", "&") may take a contextual form from the words
            // around it (Inter's dashes do), which shaping it alone would miss.
            if (!hasLetterOrDigit) return false;
            var word = Word(text, i, end - i, rightToLeft);
            if (word.Length == 0) return false;
            for (var j = i; j < end; j++)
            {
                var at = 3 * (j - i);
                scratch[j] = new CellGlyph(word[at], word[at + 1], (short)word[at + 2], InListTypeface: false);
                width += word[at + 1] * scale;
            }

            i = end - 1;
        }

        return true;
    }

    // Right to left: Hebrew letters and single spaces between words only (they take the Hebrew
    // direction). Left to right: no Hebrew at all, so no bidi reordering is ever needed.
    private static bool Allowed(string text, int i, bool rightToLeft) =>
        rightToLeft ? IsHebrewLetter(text[i]) || (text[i] == ' ' && text[i - 1] != ' ') : !IsHebrewLetter(text[i]);

    private bool Simple(char c, out ushort glyph, out ushort advance)
    {
        glyph = advance = 0;
        if (c >= Limit) return false;
        var state = states[c];
        if (state == 0)
        {
            var candidate = (c >= 0x20 && !(c >= 0x7F && c < 0xA0) && !(c >= 0x300 && c < 0x370) && c < 0x530)
                || IsHebrewLetter(c)
                || (c >= 0x2000 && !(c >= 0x200B && c <= 0x200F) && !(c >= 0x2028 && c <= 0x202E) && !(c >= 0x2066 && c <= 0x206F));
            if (candidate
                && glyphTypeface.CharacterToGlyphMap.TryGetGlyph(c, out var found) && found != 0
                && glyphTypeface.TryGetHorizontalGlyphAdvance(found, out var foundAdvance))
            {
                glyphs[c] = found;
                advances[c] = foundAdvance;
                state = 1;
            }
            else
            {
                state = 2;
            }

            states[c] = state;
        }

        if (state != 1) return false;
        glyph = glyphs[c];
        advance = advances[c];
        return true;
    }

    /// <summary>The cached shape of the word at <paramref name="start"/>; empty when it is not one glyph per character.</summary>
    private ushort[] Word(string text, int start, int length, bool rightToLeft)
    {
        var span = text.AsSpan(start, length);
        if (youngWords.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(span, out var shape)) return shape;
        if (oldWords.GetAlternateLookup<ReadOnlySpan<char>>().Remove(span, out var key, out shape))
        {
            AddWord(key, shape);
            return shape;
        }

        shape = ShapeWord(text, start, length, rightToLeft);
        AddWord(span.ToString(), shape);
        return shape;
    }

    private void AddWord(string word, ushort[] shape)
    {
        if (youngWords.Count >= WordGeneration)
        {
            (oldWords, youngWords) = (youngWords, oldWords);
            youngWords.Clear();
        }

        youngWords[word] = shape;
    }

    private ushort[] ShapeWord(string text, int start, int length, bool rightToLeft)
    {
        WordShapings++;
        using var shaped = TextShaper.Current.ShapeText(
            text.AsMemory(start, length),
            new TextShaperOptions(glyphTypeface, designEm, (sbyte)(rightToLeft ? 1 : 0), CultureInfo.CurrentCulture));
        if (shaped.Length != length) return NotSimple;
        var shape = new ushort[3 * length];
        for (var k = 0; k < length; k++)
        {
            var info = shaped[k];

            // Right to left, the shaper returns glyphs in visual order: they are kept in logical order.
            var i = rightToLeft ? length - 1 - k : k;
            if ((info.GlyphCluster != start + i && info.GlyphCluster != i)
                || info.GlyphOffset.Y != 0
                || info.GlyphOffset.X != Math.Round(info.GlyphOffset.X) || Math.Abs(info.GlyphOffset.X) > short.MaxValue
                || info.GlyphAdvance < 0 || info.GlyphAdvance > ushort.MaxValue || info.GlyphAdvance != Math.Round(info.GlyphAdvance))
            {
                return NotSimple;
            }

            // Right to left, some fonts kern partly with an x offset: it stays with its glyph.
            shape[3 * i] = info.GlyphIndex;
            shape[(3 * i) + 1] = (ushort)info.GlyphAdvance;
            shape[(3 * i) + 2] = (ushort)(short)info.GlyphOffset.X;
        }

        return shape;
    }
}

/// <summary>
/// One glyph of a cell run in design units: its id, advance and x offset. A space or ellipsis
/// comes from the list's typeface (<see cref="InListTypeface"/>); right to left, the letters may
/// come from another (the Hebrew fallback), so the two scale differently.
/// </summary>
internal readonly record struct CellGlyph(ushort Glyph, ushort Advance, short Offset, bool InListTypeface)
{
    /// <summary>The advance in pixels: design units times the scale of the typeface the glyph comes from.</summary>
    public double AdvanceIn(double scale, double listScale) => Advance * (InListTypeface ? listScale : scale);
}

/// <summary>
/// A cell run's glyphs as <see cref="GlyphInfo"/>s, made on demand from <see cref="CellGlyph"/>s (8
/// bytes a glyph against <see cref="GlyphInfo"/>'s 32), so a new run allocates a quarter as much.
/// The glyphs are in logical order, an ellipsis last; right to left, the run reads them from the
/// last. A glyph's cluster is its index in logical order.
/// </summary>
internal sealed class CellGlyphs(CellGlyph[] glyphs, double scale, double listScale, bool rightToLeft) : IReadOnlyList<GlyphInfo>
{
    public int Count => glyphs.Length;

    public GlyphInfo this[int index]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)glyphs.Length, nameof(index));
            var i = rightToLeft ? glyphs.Length - 1 - index : index;
            var glyph = glyphs[i];
            var advance = glyph.AdvanceIn(scale, listScale);
            return glyph.Offset == 0
                ? new GlyphInfo(glyph.Glyph, i, advance)
                : new GlyphInfo(glyph.Glyph, i, advance, new Vector(glyph.Offset * scale, 0));
        }
    }

    public IEnumerator<GlyphInfo> GetEnumerator()
    {
        for (var k = 0; k < glyphs.Length; k++) yield return this[k];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// Cell text as glyph runs: <see cref="Run"/>, and for trimmed right-to-left text the ellipsis in
/// the list's typeface (<see cref="Ellipsis"/>, positioned by its baseline origin).
/// </summary>
internal readonly record struct CellRun(GlyphRun Run, GlyphRun? Ellipsis, double Width);
