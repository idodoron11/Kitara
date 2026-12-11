using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Kitara.App.Controls.TrackList;

namespace Kitara.App.Tests.Controls;

/// <summary>
/// Cell text drawn through the track list's word shape cache matches the same text shaped whole by
/// a text layout (Avalonia's shaper, kerning, font fallback, ellipsis trimming): no differing pixel.
/// </summary>
public sealed class CellTextTests
{
    private const double FontSize = 12;
    private const int RowHeight = 22;
    private const int Left = 10;
    private const int ReferenceLeft = 420;

    public static TheoryData<string, int, HorizontalAlignment> Latin => new()
    {
        { "AVATAR Wave Tokyo", 300, HorizontalAlignment.Left },        // kerning pairs: AV, AT, Wa, To
        { "Ain't No Sunshine (Remastered 2011)", 300, HorizontalAlignment.Left },
        { "Ain't No Sunshine (Remastered 2011)", 120, HorizontalAlignment.Left }, // trimmed with an ellipsis
        { "Yellow Tower, Pt. 2", 60, HorizontalAlignment.Left },
        { "Mötley Crüe Live at the Fox", 300, HorizontalAlignment.Left },
        { "Wave Valley", 300, HorizontalAlignment.Right },
        { "4:07", 37, HorizontalAlignment.Right },
    };

    public static TheoryData<string, int, HorizontalAlignment> Hebrew => new()
    {
        { "עכשיו זה ברור", 300, HorizontalAlignment.Left },
        { "שמש ירושלים של זהב", 300, HorizontalAlignment.Left },
        { "שמש ירושלים של זהב", 70, HorizontalAlignment.Left },          // trimmed
        { "איה כורם", 300, HorizontalAlignment.Right },
    };

    [AvaloniaTheory]
    [MemberData(nameof(Latin))]
    public void Latin_text_from_the_word_cache_matches_shaped_text(string text, int width, HorizontalAlignment alignment) =>
        AssertMatchesShapedText(text, width, alignment);

    [AvaloniaTheory]
    [MemberData(nameof(Hebrew))]
    public void Hebrew_text_from_the_word_cache_matches_shaped_text(string text, int width, HorizontalAlignment alignment) =>
        AssertMatchesShapedText(text, width, alignment);

    [AvaloniaFact]
    public void Hebrew_text_is_drawn_from_the_word_cache_when_the_list_font_itself_has_Hebrew()
    {
        // The bundled Hebrew font as the list's own font, as Segoe UI is on Windows: no fallback is involved.
        var hebrewListFont = new Typeface(TestAppBuilder.HebrewFallback);
        AssertMatchesShapedText("עכשיו זה ברור", 300, HorizontalAlignment.Left, typeface: hebrewListFont);
        AssertMatchesShapedText("איה כורם", 300, HorizontalAlignment.Right, typeface: hebrewListFont);
    }

    [AvaloniaFact]
    public void Text_cut_in_a_font_without_an_ellipsis_is_still_drawn_as_shaped_text()
    {
        // The bundled Hebrew font has no ellipsis: a cut cell is laid out whole, which draws the fallback's.
        var hebrewListFont = new Typeface(TestAppBuilder.HebrewFallback);
        AssertMatchesShapedText("שמש ירושלים של זהב", 70, HorizontalAlignment.Left, fromWords: false, typeface: hebrewListFont);
    }

    [AvaloniaFact]
    public void Text_the_word_cache_does_not_cover_is_still_drawn_as_shaped_text()
    {
        // Mixed directions are laid out whole, and so is a dash standing alone: its form depends on its neighbours.
        AssertMatchesShapedText("Tel Aviv תל אביב 1987", 300, HorizontalAlignment.Left, fromWords: false);
        AssertMatchesShapedText("Mötley Crüe – Live at the Fox", 300, HorizontalAlignment.Left, fromWords: false);
    }

    [AvaloniaFact]
    public void A_run_from_cached_words_costs_a_few_bytes_a_glyph()
    {
        // A random jump builds new runs for most cells: what a run costs is what a jump allocates.
        const string text = "Quiet Machine Avenue and the Long Walk Home";
        var cellText = new CellText(new Typeface(FontFamily.Default), FontSize);
        Assert.True(cellText.DrawsFromWords(text, 1000));
        Assert.True(cellText.DrawsFromWords(text, 999));

        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.True(cellText.DrawsFromWords(text, 998));
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // Avalonia's GlyphInfo is 32 bytes a glyph; the run keeps 8. The fixed part is Avalonia's GlyphRun
        // object (about 150 bytes) and the run's own small objects.
        const int FixedPart = 300;
        Assert.True(allocated <= FixedPart + (12 * text.Length), $"a {text.Length}-glyph run allocated {allocated} bytes");
    }

    private static void AssertMatchesShapedText(string text, int width, HorizontalAlignment alignment, bool fromWords = true, Typeface? typeface = null)
    {
        typeface ??= new Typeface(FontFamily.Default);
        var cellText = new CellText(typeface.Value, FontSize);
        Assert.Equal(fromWords, cellText.DrawsFromWords(text, width));

        var pair = new TextPair(cellText, typeface.Value, text, width, alignment);
        var window = new Window { Width = 800, Height = 100, Content = pair, Background = Brushes.White };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        var drawn = Pixels(window, new PixelRect(Left - 4, 0, width + 8, RowHeight));
        var shaped = Pixels(window, new PixelRect(ReferenceLeft - 4, 0, width + 8, RowHeight));
        window.Close();

        Assert.Contains(drawn, b => b < 128); // something was drawn
        var differing = Enumerable.Range(0, drawn.Length).Count(i => drawn[i] != shaped[i]);
        Assert.True(differing == 0, $"'{text}' at {width} px: {differing} channel values differ from the shaped text");
    }

    private static byte[] Pixels(Window window, PixelRect rect)
    {
        using var frame = window.CaptureRenderedFrame()!;
        var pixels = new byte[rect.Width * rect.Height * 4];
        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            frame.CopyPixels(rect, handle.AddrOfPinnedObject(), pixels.Length, rect.Width * 4);
        }
        finally
        {
            handle.Free();
        }

        return pixels;
    }

    /// <summary>Draws the text through <see cref="CellText"/> on the left and as a whole-string text layout, baselines aligned, on the right.</summary>
    private sealed class TextPair(CellText cellText, Typeface typeface, string text, int width, HorizontalAlignment alignment) : Control
    {
        public override void Render(DrawingContext context)
        {
            var cell = new Rect(Left, 0, width, RowHeight);
            cellText.Draw(context, Brushes.Black, text, cell, alignment);

            var reference = cell.WithX(ReferenceLeft);
            using var layout = CellText.Layout(text, typeface, FontSize, Brushes.Black, width);
            var x = alignment == HorizontalAlignment.Right ? reference.Right - layout.WidthIncludingTrailingWhitespace : reference.X;
            layout.Draw(context, new Point(x, cellText.BaselineIn(reference) - layout.Baseline));
        }
    }
}
