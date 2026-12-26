using Avalonia;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace Kitara.App.Controls.TrackList;

/// <summary>
/// Draws cell text cheaply enough for smooth scrolling: as glyph runs built from the per-word shape cache
/// (<see cref="GlyphTable"/>, kerning kept), trimmed with an ellipsis to the cell like
/// <see cref="TextTrimming.CharacterEllipsis"/>. A run carries no brush or position, so one cached
/// run serves every row, colour and place. Strings the word cache does not cover (other scripts,
/// mixed directions, characters the font lacks) are drawn from a cached text layout, which shapes
/// the whole string with font fallback and bidi. Both caches keep two generations. UI-thread-only.
/// </summary>
internal sealed class CellText
{
    private const int RunGeneration = 10_000;
    private const int LayoutGeneration = 2_000;

    private readonly Typeface typeface;
    private readonly double size;
    private readonly GlyphTable table;
    private readonly TwoGenerationCache<(string Text, int Width), CellRun?> runs = new(RunGeneration);
    private readonly TwoGenerationCache<(string Text, int Width, IBrush Brush), TextLayout> layouts = new(LayoutGeneration);

    public CellText(Typeface typeface, double size)
    {
        this.typeface = typeface;
        this.size = size;
        table = GlyphTable.For(typeface);
        var metrics = typeface.GlyphTypeface.Metrics;
        var scale = size / metrics.DesignEmHeight;
        Baseline = -metrics.Ascent * scale;
        LineHeight = metrics.LineSpacing * scale;
    }

    /// <summary>The height of one line of text.</summary>
    public double LineHeight { get; }

    /// <summary>The distance from the top of a line to its baseline.</summary>
    public double Baseline { get; }

    /// <summary>How many strings were laid out whole (not drawn from the word cache), for diagnostics and tests.</summary>
    public int LayoutsMade { get; private set; }

    /// <summary>Where the baseline of text drawn in <paramref name="cell"/> lies: text is centred vertically.</summary>
    public double BaselineIn(Rect cell) => cell.Y + ((cell.Height - LineHeight) / 2) + Baseline;

    /// <summary>A one-line text layout trimmed like cell text: the shaped path that cell text matches.</summary>
    public static TextLayout Layout(string text, Typeface typeface, double size, IBrush brush, double width) =>
        new(
            text,
            typeface,
            size,
            brush,
            TextAlignment.Left,
            TextWrapping.NoWrap,
            TextTrimming.CharacterEllipsis,
            null,
            FlowDirection.LeftToRight,
            width,
            double.PositiveInfinity,
            0,
            0,
            1);

    /// <summary>The whole pixels that <paramref name="text"/> needs to be drawn untrimmed.</summary>
    public double WidthOf(string text)
    {
        if (text.Length == 0) return 0;
        var width = table.Build(text, size, int.MaxValue, Baseline) is { } run
            ? run.Width
            : LayoutOf(text, short.MaxValue, Brushes.Black).WidthIncludingTrailingWhitespace;
        return Math.Ceiling(width);
    }

    /// <summary>Draws <paramref name="text"/> in <paramref name="cell"/>, centred vertically, trimmed to its width.</summary>
    public void Draw(DrawingContext context, IBrush brush, string text, Rect cell, HorizontalAlignment alignment)
    {
        if (text.Length == 0 || cell.Width < 1) return;
        var width = (int)cell.Width;
        if (!runs.TryGet((text, width), out var run))
        {
            run = table.Build(text, size, width, Baseline);
            runs.Add((text, width), run);
        }

        if (run is { } glyphs)
        {
            var x = alignment == HorizontalAlignment.Right ? cell.Right - glyphs.Width : cell.X;
            using (context.PushTransform(Matrix.CreateTranslation(x, cell.Y + ((cell.Height - LineHeight) / 2))))
            {
                context.DrawGlyphRun(brush, glyphs.Run);
                if (glyphs.Ellipsis is { } ellipsis) context.DrawGlyphRun(brush, ellipsis);
            }

            return;
        }

        var layout = LayoutOf(text, width, brush);
        var left = alignment == HorizontalAlignment.Right ? cell.Right - layout.WidthIncludingTrailingWhitespace : cell.X;
        layout.Draw(context, new Point(left, BaselineIn(cell) - layout.Baseline));
    }

    /// <summary>Whether <paramref name="text"/> at <paramref name="width"/> is drawn from the word cache rather than laid out whole.</summary>
    public bool DrawsFromWords(string text, int width) => table.Build(text, size, width, Baseline) is not null;

    private TextLayout LayoutOf(string text, int width, IBrush brush)
    {
        if (layouts.TryGet((text, width, brush), out var layout)) return layout;
        LayoutsMade++;
        layout = Layout(text, typeface, size, brush, width);
        layouts.Add((text, width, brush), layout);
        return layout;
    }
}
