// PROTOTYPE: Kitara's own track list, one custom-drawn control (no ListBox, no item containers).
// The body draws only the rows in view straight from TrackView.Rows; selection is a flag per track id.
using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;

namespace KitaraProto;

public sealed class Column
{
    public required Field F { get; init; }
    public double Width;                 // preferred width; shown width differs only in fit-to-panel mode
}

/// <summary>Shared playback stand-in: which track plays. Both grids draw the marker from it.</summary>
public static class Playback
{
    public static Track? Playing;
    public static event Action? Changed;
    public static void Play(Track t) { Playing = t; Changed?.Invoke(); }
}

static class Draw
{
    public static readonly Typeface Face = new(FontFamily.Default);
    public static readonly Typeface Bold = new(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold);
    public static readonly Geometry Star = StreamGeometry.Parse("M12,2.5L14.9,8.6L21.5,9.3L16.6,13.8L18,20.4L12,17L6,20.4L7.4,13.8L2.5,9.3L9.1,8.6Z");
    public static readonly Geometry Heart = StreamGeometry.Parse("M12,21L10.6,19.7C5.4,15 2,12 2,8.3C2,5.3 4.3,3 7.3,3C9,3 10.7,3.8 12,5.1C13.3,3.8 15,3 16.7,3C19.7,3 22,5.3 22,8.3C22,12 18.6,15 13.4,19.7Z");
    public static readonly Geometry Speaker = StreamGeometry.Parse("M3,9H7L12,4V20L7,15H3Z M15,7.5L16,6.5C19.5,9.5 19.5,14.5 16,17.5L15,16.5C17.8,14 17.8,10 15,7.5Z");
    public static readonly Geometry Arrow = StreamGeometry.Parse("M0,4L4,0L8,4Z");

    public static IBrush Res(StyledElement e, string key) =>
        e.TryFindResource(key, e.ActualThemeVariant, out var v) && v is IBrush b ? b : Brushes.Magenta;

    public static double Text(DrawingContext ctx, string s, Typeface face, double size, IBrush fg, double x, double width, double top, double height, bool right = false)
    {
        if (width < 8 || string.IsNullOrEmpty(s)) return 0;
        if (!ShapedOnly)
        {
            // V2 session 3: simple-script text is drawn from a glyph table, without a text layout.
            var gr = Glyphs(s, face, size, width);
            if (gr.Run is not null)
            {
                double lineH = gr.LineH;
                double dx = right ? Math.Max(0, width - gr.Width) : 0;
                using (ctx.PushTransform(Matrix.CreateTranslation(x + dx, top + (height - lineH) / 2))) ctx.DrawGlyphRun(fg, gr.Run);
                return gr.Width;
            }
        }
        var ft = Shaped(s, face, size, fg, width);
        double fdx = right ? Math.Max(0, width - ft.WidthIncludingTrailingWhitespace) : 0;
        ctx.DrawText(ft, new Point(x + fdx, top + (height - ft.Height) / 2));
        return ft.WidthIncludingTrailingWhitespace;
    }

    public static bool OneRender = Environment.GetCommandLineArgs().Contains("--onerender");
    public static bool CacheText = !Environment.GetCommandLineArgs().Contains("--nocache");
    /// <summary>--shapedtext: session 2's text path (a FormattedText per cell, cache cleared at 20,000 entries), for A/B runs.</summary>
    public static bool ShapedOnly = Environment.GetCommandLineArgs().Contains("--shapedtext");
    public static int CacheHits, CacheMisses, RowRenders, GlyphMisses;

    // Shaped-text cache: a fling re-draws mostly the same strings at the same widths, so shaping is the cost to avoid.
    // Session 2 cleared it at 20,000 entries (every string re-shaped after each clear); now a two-generation cache:
    // new entries go into the young table; when it is full the old table is dropped and the young one becomes old,
    // and a hit in the old table moves the entry back. An approximate LRU with no per-entry bookkeeping.
    sealed class TwoGen<TK, TV>(int half) where TK : notnull
    {
        Dictionary<TK, TV> _young = new(), _old = new();
        public bool TryGet(TK k, out TV v)
        {
            if (_young.TryGetValue(k, out v!)) return true;
            if (_old.Remove(k, out v!)) { Add(k, v); return true; }
            return false;
        }
        public void Add(TK k, TV v)
        {
            if (_young.Count >= half) { (_old, _young) = (_young, _old); _young.Clear(); }
            _young[k] = v;
        }
    }
    static readonly Dictionary<(string, Typeface, double, IBrush, int), FormattedText> _clearCache = new();
    static readonly TwoGen<(string, Typeface, double, IBrush, int), FormattedText> _shapedCache = new(10_000);
    static FormattedText Shaped(string s, Typeface face, double size, IBrush fg, double width)
    {
        var key = (s, face, size, fg, (int)width);
        if (CacheText && (ShapedOnly ? _clearCache.TryGetValue(key, out var hit) : _shapedCache.TryGet(key, out hit))) { CacheHits++; return hit; }
        CacheMisses++;
        var ft = new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, size, fg)
        { MaxTextWidth = width, Trimming = TextTrimming.CharacterEllipsis, MaxLineCount = 1 };
        if (CacheText)
        {
            if (ShapedOnly) { if (_clearCache.Count > 20_000) _clearCache.Clear(); _clearCache[key] = ft; }
            else _shapedCache.Add(key, ft);
        }
        return ft;
    }

    // Glyph runs: brush-free and position-free (drawn under a translation), so one run serves every row and colour.
    internal readonly record struct Glyphed(GlyphRun? Run, double Width, double LineH);
    static readonly TwoGen<(string, Typeface, double, int), Glyphed> _glyphCache = new(10_000);
    static Glyphed Glyphs(string s, Typeface face, double size, double width)
    {
        var key = (s, face, size, (int)width);
        if (CacheText && _glyphCache.TryGet(key, out var hit)) { CacheHits++; return hit; }
        var g = GlyphTable.For(face).Build(s, size, (int)width);
        if (g.Run is null) return g;                       // complex script: the caller shapes it (and counts the miss)
        CacheMisses++; GlyphMisses++;
        if (CacheText) _glyphCache.Add(key, g);
        return g;
    }

    /// <summary>
    /// --kerncheck: compares the glyph-table path (word-shape cache) with the shaped path for every distinct cell string,
    /// at full width and four trimming widths, at each face and size cells use: total width and the visual glyph sequence
    /// (glyph id and advance). Then fills a word cache with 500k distinct words to measure its memory.
    /// </summary>
    public static string KernCheck(IEnumerable<string> strings)
    {
        var lines = new List<string>();
        var faces = new (Typeface F, double Size)[] { (Face, 13), (Bold, 14), (Face, 11) };
        int[] widths = [100_000, 200, 120, 70, 40];
        long cases = 0, table = 0, bad = 0, fellBack = 0; var fbEx = new List<string>(); var examples = new List<string>();
        var distinct = strings.Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
        foreach (var (f, size) in faces)
            foreach (var str in distinct)
                foreach (int w in widths)
                {
                    cases++;
                    var g = GlyphTable.For(f).Build(str, size, w);
                    if (g.Run is null)
                    {
                        GlyphTable.NoKern = true; bool tableOk = GlyphTable.For(f).Build(str, size, w).Run is not null; GlyphTable.NoKern = false;
                        if (tableOk) { fellBack++; if (fbEx.Count < 12 && !fbEx.Contains(str)) fbEx.Add(str); }
                        continue;
                    }
                    table++;
                    using var tl = new TextLayout(str, f, size, Brushes.Black, TextAlignment.Left, TextWrapping.NoWrap, TextTrimming.CharacterEllipsis, null, FlowDirection.LeftToRight, w, double.PositiveInfinity, 0, 0, 1);
                    var line = tl.TextLines[0];
                    var shaped = new List<(ushort, double, Vector)>();
                    foreach (var r in line.TextRuns) if (r is ShapedTextRun sr) { var gi = sr.GlyphRun.GlyphInfos; foreach (var x in sr.ShapedBuffer.IsLeftToRight ? gi : gi) shaped.Add((x.GlyphIndex, x.GlyphAdvance, x.GlyphOffset)); }
                    var mine = g.Run.GlyphInfos.Select(x => (x.GlyphIndex, x.GlyphAdvance, x.GlyphOffset)).ToList();
                    bool same = Math.Abs(g.Width - line.WidthIncludingTrailingWhitespace) < 1e-6 && mine.Count == shaped.Count
                        && mine.Zip(shaped).All(p => p.First.Item1 == p.Second.Item1 && Math.Abs(p.First.Item2 - p.Second.Item2) < 1e-6 && Math.Abs(p.First.Item3.X - p.Second.Item3.X) < 1e-6 && Math.Abs(p.First.Item3.Y - p.Second.Item3.Y) < 1e-6);
                    if (!same) { bad++; if (examples.Count < 15) examples.Add($"  '{str}' {f.Weight} {size} w={w}: table {g.Width:0.###} [{string.Join(",", mine.Select(m => m.Item1))}] vs shaped {line.WidthIncludingTrailingWhitespace:0.###} [{string.Join(",", shaped.Select(m => m.Item1))}]"); }
                }
        lines.Add($"kerncheck: {distinct.Count} distinct strings x 3 faces x {widths.Length} widths = {cases} cases; {table} drawn from the table; {bad} differ from the shaped path");
        lines.AddRange(examples);
        lines.Add($"{fellBack} cases shaped whole only because a word was not simple: " + string.Join(" | ", fbEx));
        lines.Add($"word cache after the check: {GlyphTable.WordCount} words, {GlyphTable.WordShapes} shapings");
        // Memory at 500k distinct words: a fresh table (Bold 14 is not used for cells' words... use a dedicated typeface).
        var probe = GlyphTable.For(new Typeface(FontFamily.Default, FontStyle.Italic));
        GlyphTable.WordHalf = 1_000_000;
        var rng = new Random(1); var sb = new System.Text.StringBuilder();
        var words = new string[500_000];
        for (int i = 0; i < words.Length; i++) { sb.Clear(); int n = 4 + rng.Next(7); for (int k = 0; k < n; k++) sb.Append((char)((k == 0 ? 'A' : 'a') + rng.Next(26))); sb.Append(i); words[i] = sb.ToString(); }
        int shapes0 = GlyphTable.WordShapes;
        long before = GC.GetTotalMemory(true); var sw = Stopwatch.StartNew();
        foreach (var x in words) probe.CacheWord(x);
        double ms = sw.Elapsed.TotalMilliseconds;
        long after = GC.GetTotalMemory(true);
        lines.Add($"  ({GlyphTable.WordShapes - shapes0} shapings, {GlyphTable.WordCount} words cached)");
        lines.Add($"500k distinct words (avg {words.Average(x => x.Length):0.0} chars): shaped in {ms:0} ms ({ms * 1000 / words.Length:0.0} us/word), cache memory {(after - before) / 1048576.0:0.0} MB ({(double)(after - before) / words.Length:0} bytes/word)");
        GC.KeepAlive(words); GC.KeepAlive(probe);
        return string.Join(Environment.NewLine, lines);
    }

    public static double MeasureBound(string s, double size = 13) => GlyphTable.For(Face).WidthBound(s, size);

    /// <summary>Width of a string at the default face, without building a text layout when the glyph table covers it.</summary>
    public static double Measure(string s, double size = 13)
    {
        if (!ShapedOnly && GlyphTable.For(Face).TryWidth(s, size, out double w)) return w;
        return new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, size, Brushes.Black).WidthIncludingTrailingWhitespace;
    }

    /// <summary>
    /// Per-typeface glyph id and advance for the simple-script range (Latin, Greek, Cyrillic, general punctuation), plus
    /// Hebrew letters. Text drawn from it gets no kerning or ligatures. Left-to-right strings use the typeface itself.
    /// A string of only Hebrew letters and single inner spaces is drawn right to left from the typeface's fallback for
    /// Hebrew (the list's font, Inter, has no Hebrew; the shaper would pick the same fallback). Anything else returns
    /// null and the caller shapes the string: other scripts, combining marks or points, mixed directions, digits or
    /// punctuation in Hebrew text, and characters the typeface lacks.
    /// </summary>
    internal sealed class GlyphTable
    {
        const int Limit = 0x2100;                          // up to and including General Punctuation and currency symbols
        static bool Hebrew(char c) => c >= 0x5D0 && c <= 0x5EA;
        static readonly Dictionary<Typeface, GlyphTable> _all = new();
        public static GlyphTable For(Typeface f) { if (!_all.TryGetValue(f, out var t)) _all[f] = t = new GlyphTable(f); return t; }

        readonly GlyphTypeface _gt;
        readonly ushort[] _glyph = new ushort[Limit], _adv = new ushort[Limit];
        readonly byte[] _state = new byte[Limit];           // 0 unknown, 1 simple, 2 needs shaping
        readonly double _em, _ascent, _lineSpacing;
        readonly ushort _ellipsis, _ellipsisAdv;
        readonly Typeface _face;
        GlyphTable? _hebrew; bool _hebrewLooked;
        static GlyphInfo[] _scratch = new GlyphInfo[64];

        GlyphTable(Typeface f)
        {
            _face = f; _gt = f.GlyphTypeface;
            var m = _gt.Metrics;
            _em = m.DesignEmHeight; _ascent = -m.Ascent; _lineSpacing = m.LineSpacing;
            if (!Simple('…', out _ellipsis, out _ellipsisAdv)) { Simple('.', out _ellipsis, out _ellipsisAdv); }
        }

        public double LineHeight(double size) => _lineSpacing * size / _em;
        double Baseline(double size) => _ascent * size / _em;

        bool Simple(char c, out ushort glyph, out ushort adv)
        {
            glyph = adv = 0;
            if (c >= Limit) return false;
            byte st = _state[c];
            if (st == 0)
            {
                bool ok = c >= 0x20 && !(c >= 0x7F && c < 0xA0) && !(c >= 0x300 && c < 0x370) && c < 0x530 || Hebrew(c) || c >= 0x2000 && c < Limit && !(c >= 0x200B && c <= 0x200F) && !(c >= 0x2028 && c <= 0x202E) && !(c >= 0x2066 && c <= 0x206F);
                if (ok && _gt.CharacterToGlyphMap.TryGetGlyph(c, out ushort g) && g != 0 && _gt.TryGetHorizontalGlyphAdvance(g, out ushort a))
                { _glyph[c] = g; _adv[c] = a; st = 1; }
                else st = 2;
                _state[c] = st;
            }
            if (st != 1) return false;
            glyph = _glyph[c]; adv = _adv[c];
            return true;
        }

        /// <summary>
        /// A cheap upper bound of the width: table advances (no word shaping) plus 1% and 0.5 px for positive kerning,
        /// 1 em for a Hebrew letter (the font has none; the fallback's are narrower) and 1.5 em for any other character the table lacks. Lets auto-size skip strings that cannot be the widest.
        /// </summary>
        public double WidthBound(string s, double size)
        {
            double k = size / _em, sum = 0;
            foreach (char c in s) sum += Simple(c, out _, out ushort a) ? a * k : Hebrew(c) ? size : size * 1.5;
            return sum * 1.01 + 0.5;
        }

        public bool TryWidth(string s, double size, out double w)
        {
            if (_scratch.Length < s.Length + 1) _scratch = new GlyphInfo[s.Length * 2];
            return Fill(s, false, size / _em, out w);
        }

        // V2 session 4: kerning. Each word (a run between spaces) is shaped once by Avalonia's shaper at the design em
        // size and cached as glyph ids and design-unit advances, kerning included; a cell concatenates cached words and
        // table spaces. Kerning across a space is not applied (Inter has none). A word whose shaping is not one glyph
        // per character with zero offsets (ligatures, marks) is cached as "not simple" and the string is shaped whole.
        // --nokern: session 3's table-only advances, for A/B runs.
        public static bool NoKern = Environment.GetCommandLineArgs().Contains("--nokern");
        static readonly ushort[] NotSimple = [];
        Dictionary<string, ushort[]> _wYoung = new(StringComparer.Ordinal), _wOld = new(StringComparer.Ordinal);
        public static int WordHalf = 50_000;
        public static int WordShapes, WordCount;

        public void CacheWord(string w) => Word(w, w, 0, false);
        ushort[] Word(ReadOnlySpan<char> w, string s, int start, bool rtl)
        {
            var young = _wYoung.GetAlternateLookup<ReadOnlySpan<char>>();
            if (young.TryGetValue(w, out var v)) return v;
            if (_wOld.GetAlternateLookup<ReadOnlySpan<char>>().Remove(w, out string? key, out v)) { AddWord(key!, v!); return v!; }
            WordShapes++;
            v = ShapeWord(s, start, w.Length, rtl);
            AddWord(w.ToString(), v);
            return v;
        }
        void AddWord(string k, ushort[] v)
        {
            if (_wYoung.Count >= WordHalf) { (_wOld, _wYoung) = (_wYoung, _wOld); _wYoung.Clear(); }
            _wYoung[k] = v;
            WordCount = _wYoung.Count + _wOld.Count;
        }
        ushort[] ShapeWord(string s, int start, int len, bool rtl)
        {
            using var buf = TextShaper.Current.ShapeText(s.AsMemory(start, len),
                new TextShaperOptions(_gt, _em, (sbyte)(rtl ? 1 : 0), CultureInfo.CurrentCulture, 4 * _em, 0, null));
            var gi = buf;
            if (gi.Length != len) return NotSimple;
            var r = new ushort[3 * len];
            for (int k = 0; k < len; k++)
            {
                var g = gi[k];
                // Right to left, the shaper returns glyphs in visual order: store them back in logical order.
                int i = rtl ? len - 1 - k : k;
                if (g.GlyphCluster != start + i && g.GlyphCluster != i || g.GlyphOffset.Y != 0 || g.GlyphOffset.X != Math.Round(g.GlyphOffset.X) || Math.Abs(g.GlyphOffset.X) > short.MaxValue || g.GlyphAdvance < 0 || g.GlyphAdvance > ushort.MaxValue
                    || g.GlyphAdvance != Math.Round(g.GlyphAdvance)) return NotSimple;
                // Right to left, Segoe UI's kerning comes partly as an x offset: kept with its glyph.
                r[3 * i] = g.GlyphIndex; r[3 * i + 1] = (ushort)g.GlyphAdvance; r[3 * i + 2] = (ushort)(short)g.GlyphOffset.X;
            }
            return r;
        }

        /// <summary>Fills _scratch[0..s.Length) with logical-order glyphs for s; false if s needs whole-string shaping.</summary>
        bool Fill(string s, bool rtl, double scale, out double x)
        {
            x = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                // Right to left: Hebrew letters and single spaces between words only (they resolve to the Hebrew direction).
                // Left to right: no Hebrew at all, so no bidi reordering is ever needed.
                if (rtl ? !(Hebrew(c) || c == ' ' && s[i - 1] != ' ') : Hebrew(c)) return false;
                if (!Simple(c, out ushort g, out ushort a)) return false;
                if (c == ' ' || NoKern) { double adv = a * scale; _scratch[i] = new GlyphInfo(g, i, adv); x += adv; continue; }
                int end = i + 1;
                while (end < s.Length && s[end] != ' ') end++;
                for (int j = i + 1; j < end; j++) if ((rtl ? !Hebrew(s[j]) : Hebrew(s[j])) || !Simple(s[j], out _, out _)) return false;
                var w = Word(s.AsSpan(i, end - i), s, i, rtl);
                if (w.Length == 0) return false;
                for (int j = i; j < end; j++)
                {
                    int b = 3 * (j - i);
                    double adv = w[b + 1] * scale;
                    _scratch[j] = w[b + 2] == 0 ? new GlyphInfo(w[b], j, adv) : new GlyphInfo(w[b], j, adv, new Vector((short)w[b + 2] * scale, 0));
                    x += adv;
                }
                i = end - 1;
            }
            return true;
        }

        /// <summary>A glyph run for s, trimmed with an ellipsis to maxWidth like CharacterEllipsis; Run is null if s needs shaping.</summary>
        public Glyphed Build(string s, double size, int maxWidth)
        {
            if (!Hebrew(s[0])) return BuildRun(s, size, maxWidth, false);
            if (!_hebrewLooked)
            {
                _hebrewLooked = true;
                if (FontManager.Current.TryMatchCharacter(0x5D0, _face.Style, _face.Weight, _face.Stretch, _face.FontFamily, CultureInfo.CurrentCulture, out var fb))
                    _hebrew = For(fb);
            }
            return _hebrew is null ? default : _hebrew.BuildRun(s, size, maxWidth, true);
        }

        Glyphed BuildRun(string s, double size, int maxWidth, bool rtl)
        {
            double scale = size / _em;
            if (_scratch.Length < s.Length + 1) _scratch = new GlyphInfo[s.Length * 2];
            if (rtl && s[^1] == ' ') return default;
            if (!Fill(s, rtl, scale, out double x)) return default;
            int n = s.Length;
            bool trimmed = x > maxWidth;
            if (trimmed)
            {
                // Keep whole characters while they fit with the ellipsis after them. A space before the ellipsis stays, as
                // in the shaped path (session 3 dropped it, which put the ellipsis one space early).
                double ell = _ellipsisAdv * scale, fit = 0; n = 0;
                while (n < s.Length && fit + _scratch[n].GlyphAdvance + ell <= maxWidth) fit += _scratch[n++].GlyphAdvance;
                _scratch[n] = new GlyphInfo(_ellipsis, n, ell);
                x = fit + ell; n++;
            }
            var infos = new GlyphInfo[n];                   // the run keeps its glyph list, so this one array is per cached run
            Array.Copy(_scratch, infos, n);
            // Right to left in a left-to-right list: the kept letters read from the right, and the ellipsis (a neutral
            // at the end of a left-to-right paragraph) stays at the right end, as the shaped path draws it.
            if (rtl) Array.Reverse(infos, 0, trimmed ? n - 1 : n);
            var run = new GlyphRun(_gt, size, s.AsMemory(), infos, new Point(0, Baseline(size)));
            return new Glyphed(run, x, LineHeight(size));
        }
    }

    static readonly Dictionary<IBrush, IPen> _pens = new();
    public static IPen OutlinePen(IBrush b) { if (!_pens.TryGetValue(b, out var p)) _pens[b] = p = new ImmutablePen(((ISolidColorBrush)b).Color.ToUInt32(), 1.5); return p; }

    public static void Icon(DrawingContext ctx, Geometry g, IBrush fill, double x, double y, double size, IPen? pen = null)
    {
        using (ctx.PushTransform(Matrix.CreateScale(size / 24, size / 24) * Matrix.CreateTranslation(x, y)))
            ctx.DrawGeometry(fill, pen, g);
    }
}

public sealed class TrackGrid : Grid
{
    public const double RowH = 26, HeaderH = 26, Indent = 18;
    public static KeyModifiers Cmd => OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

    public TrackView View { get; private set; }
    public List<Column> Columns { get; } = new();
    public string Name2 { get; }
    bool _fit;
    public bool FitToWidth { get => _fit; set { _fit = value; UpdateScroll(); Redraw(); Changed?.Invoke(); } }

    // Selection and focus. Rows are view positions; selection is per track id so it survives re-sorting.
    public bool[] Selected { get; private set; }
    public int SelectedCount { get; private set; }
    public int Anchor = -1, FocusRow = -1, FocusCol = 1, HoverRow = -1;
    public double OffsetX, OffsetY;

    public event Action? Changed;                 // state the window prints in its status line
    public string LastAction { get; set; } = "";

    readonly HeaderBar _header;
    internal readonly Body _body;
    readonly ScrollBar _v, _h;
    readonly Canvas _overlay;
    TextBox? _editor; int _editRow = -1, _editCol = -1;

    // Render timing for the benchmark
    public readonly List<double> RenderMs = new();
    public bool RecordRender;

    public TrackGrid(string name, TrackView view, IEnumerable<string> columnIds)
    {
        Name2 = name;
        View = view;
        Selected = new bool[view.Lib.Tracks.Count];
        foreach (var id in columnIds) { var f = Fields.Get(id); Columns.Add(new Column { F = f, Width = f.DefaultWidth }); }

        RowDefinitions = new RowDefinitions("Auto,*,Auto");
        ColumnDefinitions = new ColumnDefinitions("*,Auto");
        ClipToBounds = true;

        _header = new HeaderBar(this);
        _body = new Body(this);
        _overlay = new Canvas { IsHitTestVisible = true };
        _v = new ScrollBar { Orientation = Orientation.Vertical, AllowAutoHide = false };
        _h = new ScrollBar { Orientation = Orientation.Horizontal, AllowAutoHide = false };
        SetRow(_header, 0); SetRow(_body, 1); SetRow(_overlay, 1); SetRow(_v, 1); SetColumn(_v, 1); SetRow(_h, 2);
        Children.Add(_header); Children.Add(_body); Children.Add(_overlay); Children.Add(_v); Children.Add(_h);
        _overlay.IsHitTestVisible = false;

        _v.GetObservable(RangeBase.ValueProperty).Subscribe(new Obs<double>(v => { if (Math.Abs(v - OffsetY) > 0.1) { OffsetY = v; CommitEdit(); Scrolled(); } }));
        _h.GetObservable(RangeBase.ValueProperty).Subscribe(new Obs<double>(v => { if (Math.Abs(v - OffsetX) > 0.1) { OffsetX = v; CommitEdit(); Redraw(); } }));
        _body.SizeChanged += (_, _) => UpdateScroll();
        Playback.Changed += Redraw;
        ActualThemeVariantChanged += (_, _) => Redraw();

        DragDrop.SetAllowDrop(_body, true);
        _body.AddHandler(DragDrop.DragOverEvent, OnDragOver);
        _body.AddHandler(DragDrop.DragLeaveEvent, (_, _) => { _dropRow = -1; Redraw(); });
        _body.AddHandler(DragDrop.DropEvent, OnDrop);
    }

    sealed class Obs<T>(Action<T> a) : IObserver<T>
    {
        public void OnNext(T v) => a(v);
        public void OnError(Exception e) { }
        public void OnCompleted() { }
    }

    public void Rebuild(bool keepFocusTrack = true)
    {
        var focusTrack = View.TrackAt(FocusRow);
        View.Build();
        if (Selected.Length != View.Lib.Tracks.Count) { Selected = new bool[View.Lib.Tracks.Count]; SelectedCount = 0; }
        FocusRow = Anchor = -1;
        if (keepFocusTrack && focusTrack is not null)
        {
            int r = Array.IndexOf(View.Rows, focusTrack.Id);
            if (r >= 0) { FocusRow = Anchor = r; EnsureVisible(r); }
        }
        UpdateScroll(); Redraw();
        _body.Peer?.InvalidateRows();
        Changed?.Invoke();
    }

    public void Redraw()
    {
        _body.InvalidateVisual(); _header.InvalidateVisual();
        if (_body.ProxiesActive) { _body.InvalidateArrange(); foreach (var p in _body.Children) p.InvalidateVisual(); }
    }
    /// <summary>Vertical scroll only: row visuals move, and only rows that change content redraw.</summary>
    public void Scrolled() { if (Draw.OneRender) _body.InvalidateVisual(); _body.InvalidateArrange(); }
    public double RenderAcc;
    public void FocusList() => _body.Focus();

    // ---------- geometry ----------
    public double AvailWidth => Math.Max(0, _body.Bounds.Width - Indent);
    public double TotalWidth => Columns.Sum(c => c.Width);
    public double Scale => FitToWidth && TotalWidth > 0 ? AvailWidth / TotalWidth : 1;
    public double ShownWidth(int i) => Columns[i].Width * Scale;
    public double ColLeft(int i) { double x = Indent - OffsetX; for (int k = 0; k < i; k++) x += ShownWidth(k); return x; }
    public int ColAt(double x)
    {
        double cx = Indent - OffsetX;
        for (int i = 0; i < Columns.Count; i++) { double w = ShownWidth(i); if (x >= cx && x < cx + w) return i; cx += w; }
        return -1;
    }
    public int RowAt(double y) { int r = (int)Math.Floor((y + OffsetY) / RowH); return r >= 0 && r < View.Rows.Length ? r : -1; }
    public Rect RowRect(int r) => new(0, r * RowH - OffsetY, _body.Bounds.Width, RowH);

    void UpdateScroll()
    {
        Wake.Active();
        double vh = _body.Bounds.Height, vw = _body.Bounds.Width;
        double extentY = View.Rows.Length * RowH, extentX = FitToWidth ? 0 : Indent + TotalWidth;
        OffsetY = Math.Clamp(OffsetY, 0, Math.Max(0, extentY - vh));
        OffsetX = Math.Clamp(OffsetX, 0, Math.Max(0, extentX - vw));
        _v.Maximum = Math.Max(0, extentY - vh); _v.ViewportSize = vh; _v.Value = OffsetY; _v.SmallChange = RowH; _v.LargeChange = vh;
        _h.Maximum = Math.Max(0, extentX - vw); _h.ViewportSize = vw; _h.Value = OffsetX; _h.SmallChange = 20; _h.LargeChange = vw;
        _h.IsVisible = !FitToWidth && extentX > vw;
    }

    public void ScrollTo(double y) { OffsetY = y; UpdateScroll(); CommitEdit(); Scrolled(); }

    public void EnsureVisible(int row)
    {
        double top = row * RowH, vh = _body.Bounds.Height;
        if (top < OffsetY) OffsetY = top;
        else if (top + RowH > OffsetY + vh) OffsetY = top + RowH - vh;
        UpdateScroll();
    }

    void EnsureColVisible(int col)
    {
        if (FitToWidth || col < 0) return;
        double left = ColLeft(col) + OffsetX, w = ShownWidth(col), vw = _body.Bounds.Width;
        if (left - Indent < OffsetX) OffsetX = left - Indent;
        else if (left + w > OffsetX + vw) OffsetX = left + w - vw;
        UpdateScroll();
    }

    // ---------- selection ----------
    public void ClearSelection() { Array.Clear(Selected); SelectedCount = 0; }
    public void SetSel(int id, bool on) { if (Selected[id] != on) { Selected[id] = on; SelectedCount += on ? 1 : -1; } }
    public void SelectAll() { ClearSelection(); foreach (var id in View.Rows) if (id >= 0) SetSel(id, true); }

    public void SelectRange(int a, int b, bool add)
    {
        if (!add) ClearSelection();
        if (a > b) (a, b) = (b, a);
        for (int r = Math.Max(0, a); r <= b && r < View.Rows.Length; r++) if (View.Rows[r] >= 0) SetSel(View.Rows[r], true);
    }

    public void SelectGroup(int headerRow, bool add)
    {
        var g = View.HeaderAt(headerRow); if (g is null) return;
        SelectRange(g.FirstRow + 1, g.FirstRow + g.Count, add);
        FocusRow = Anchor = g.FirstRow + 1;
    }

    int NextTrackRow(int from, int dir)
    {
        int r = from;
        while (r >= 0 && r < View.Rows.Length && View.Rows[r] < 0) r += dir;
        if (r < 0 || r >= View.Rows.Length) { r = from; while (r >= 0 && r < View.Rows.Length && View.Rows[r] < 0) r -= dir; }
        return r >= 0 && r < View.Rows.Length ? r : -1;
    }

    public IEnumerable<int> SelectedIdsInViewOrder() { foreach (var id in View.Rows) if (id >= 0 && Selected[id]) yield return id; }

    public void Activate(int row)
    {
        var t = View.TrackAt(row); if (t is null) return;
        Playback.Play(t); LastAction = $"play: {t.Artist} – {t.Title}"; Changed?.Invoke();
    }

    // ---------- sorting / columns ----------
    public void SortBy(Field? f)
    {
        if (f is null) { View.SortField = null; View.SortDescending = false; }
        else if (View.SortField == f) View.SortDescending = !View.SortDescending;
        else { View.SortField = f; View.SortDescending = false; }
        Rebuild();
        LastAction = $"sort {(f is null ? "natural order" : f.Caption + (View.SortDescending ? " desc" : " asc"))}: {View.LastBuildMs:0} ms";
        Changed?.Invoke();
    }

    public void AutoSize(int col)
    {
        var c = Columns[col];
        if (c.F.Kind == FieldKind.Rating) { c.Width = 76; return; }
        if (c.F.Kind == FieldKind.Love) { c.Width = 40; return; }
        double w = Draw.Measure(c.F.Caption) + 24;
        // Every track of the library, not only the drawn rows (group header rows carry no cell text, so they never count).
        w = Math.Max(w, View.Lib.WidestText(c.F, s => Draw.Measure(s), s => Draw.MeasureBound(s)) + 14);
        c.Width = Math.Min(w, 600);
    }

    public void ToggleColumn(Field f)
    {
        int i = Columns.FindIndex(c => c.F == f);
        if (i >= 0) { if (Columns.Count > 1) Columns.RemoveAt(i); }
        else Columns.Add(new Column { F = f, Width = f.DefaultWidth });
        FocusCol = Math.Min(FocusCol, Columns.Count - 1);
        UpdateScroll(); Redraw(); _body.Peer?.InvalidateRows(); Changed?.Invoke();
    }

    public void MoveColumn(int from, int to)
    {
        if (from == to || from < 0) return;
        var c = Columns[from]; Columns.RemoveAt(from);
        Columns.Insert(Math.Clamp(to > from ? to - 1 : to, 0, Columns.Count), c);
        LastAction = $"moved column {c.F.Caption}"; Redraw(); Changed?.Invoke();
    }

    public ContextMenu ColumnMenu()
    {
        var m = new ContextMenu();
        var items = new List<object>();
        foreach (var f in Fields.All)
        {
            var mi = new MenuItem { Header = f.Caption, ToggleType = MenuItemToggleType.CheckBox, IsChecked = Columns.Any(c => c.F == f) };
            mi.Click += (_, _) => ToggleColumn(f);
            items.Add(mi);
        }
        items.Add(new Separator());
        var auto = new MenuItem { Header = "Auto-size all columns" };
        auto.Click += (_, _) => { for (int i = 0; i < Columns.Count; i++) AutoSize(i); UpdateScroll(); Redraw(); };
        items.Add(auto);
        var fit = new MenuItem { Header = "Keep columns fitted to panel width", ToggleType = MenuItemToggleType.CheckBox, IsChecked = FitToWidth };
        fit.Click += (_, _) => FitToWidth = !FitToWidth;
        items.Add(fit);
        var nat = new MenuItem { Header = View.IsPlaylist ? "Restore playlist order" : "Restore natural order" };
        nat.Click += (_, _) => SortBy(null);
        items.Add(nat);
        m.ItemsSource = items;
        return m;
    }

    public ContextMenu BodyMenu()
    {
        var items = new List<object>();
        foreach (var g in Enum.GetValues<GroupBy>())
        {
            if (View.IsPlaylist && g != GroupBy.None) continue;
            var mi = new MenuItem { Header = g == GroupBy.None ? "No grouping" : $"Group by {g}", ToggleType = MenuItemToggleType.Radio, IsChecked = View.Group == g };
            mi.Click += (_, _) => { View.Group = g; Rebuild(); LastAction = $"group {g}: {View.LastBuildMs:0} ms"; Changed?.Invoke(); };
            items.Add(mi);
        }
        items.Add(new Separator());
        var play = new MenuItem { Header = "Play", InputGesture = new KeyGesture(Key.Enter) };
        play.Click += (_, _) => Activate(FocusRow);
        var edit = new MenuItem { Header = "Edit clicked column", InputGesture = new KeyGesture(Key.F2) };
        edit.Click += (_, _) => BeginEdit(FocusRow, FocusCol);
        var all = new MenuItem { Header = "Select all", InputGesture = new KeyGesture(Key.A, Cmd) };
        all.Click += (_, _) => { SelectAll(); Redraw(); Changed?.Invoke(); };
        items.AddRange([play, edit, all]);
        return new ContextMenu { ItemsSource = items };
    }

    // ---------- inline editing ----------
    public void BeginEdit(int row, int col)
    {
        var t = View.TrackAt(row);
        if (t is null || col < 0 || col >= Columns.Count) return;
        int c = col;
        while (c < Columns.Count && Columns[c].F.Set is null) c++;
        if (c >= Columns.Count) { LastAction = $"{Columns[col].F.Caption} is not editable inline"; Changed?.Invoke(); return; }
        CommitEdit();
        EnsureVisible(row); EnsureColVisible(c); Redraw();
        _editRow = row; _editCol = c; FocusCol = c;
        var rr = RowRect(row);
        _editor = new TextBox
        {
            Text = Columns[c].F.Text(t), FontSize = 13, MinHeight = 0, Height = RowH, Padding = new Thickness(3, 2),
            Width = Math.Max(40, ShownWidth(c)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(0),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        Canvas.SetLeft(_editor, ColLeft(c)); Canvas.SetTop(_editor, rr.Y);
        _editor.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { CommitEdit(); _body.Focus(); e.Handled = true; }
            else if (e.Key == Key.Escape) { CancelEdit(); _body.Focus(); e.Handled = true; }
            else if (e.Key == Key.Tab)
            {
                int r = _editRow, next = _editCol + (e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
                CommitEdit();
                if (next >= 0 && next < Columns.Count) BeginEdit(r, next);
                e.Handled = true;
            }
        };
        _editor.LostFocus += (_, _) => CommitEdit();
        _overlay.IsHitTestVisible = true;
        _overlay.Children.Add(_editor);
        Dispatcher.UIThread.Post(() => { _editor?.Focus(); _editor?.SelectAll(); }, DispatcherPriority.Input);
    }

    public void CommitEdit()
    {
        if (_editor is null) return;
        var ed = _editor; _editor = null;
        var t = View.TrackAt(_editRow); var f = Columns[_editCol].F;
        if (t is not null && ed.Text != f.Text(t))
        {
            f.Set!(t, ed.Text ?? "");
            t.NotWritten = true; View.Lib.Edited(t, f);
            LastAction = $"edited {f.Caption} of track {t.Id} (marked not written; list keeps its order until re-sorted)";
        }
        _overlay.Children.Clear(); _overlay.IsHitTestVisible = false;
        Redraw(); Changed?.Invoke();
    }

    void CancelEdit() { _editor = null; _overlay.Children.Clear(); _overlay.IsHitTestVisible = false; LastAction = "edit cancelled"; Changed?.Invoke(); }

    // ---------- drag and drop ----------
    public static readonly DataFormat<string> TrackIdsFormat = DataFormat.CreateStringApplicationFormat("kitara-track-ids");
    static TrackGrid? _dragSource;
    int _dropRow = -1;
    public int DropRow => _dropRow;

    internal async void StartDrag(PointerPressedEventArgs press)
    {
        var ids = SelectedIdsInViewOrder().ToArray();
        if (ids.Length == 0) return;
        var item = new DataTransferItem();
        item.Set(TrackIdsFormat, string.Join(',', ids));
        item.SetText(string.Join(Environment.NewLine, ids.Select(i => View.Lib.Tracks[i].Path)));
        var data = new DataTransfer(); data.Add(item);
        _dragSource = this;
        var sw = Stopwatch.StartNew();
        var result = await DragDrop.DoDragDropAsync(press, data, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
        _dragSource = null;
        LastAction = $"drag of {ids.Length} tracks ended: {result} ({sw.ElapsedMilliseconds} ms incl. user time)";
        Changed?.Invoke();
    }

    void OnDragOver(object? s, DragEventArgs e)
    {
        bool tracks = e.DataTransfer.Contains(TrackIdsFormat);
        bool files = e.DataTransfer.Contains(DataFormat.File);
        if (!View.IsPlaylist || (!tracks && !files)) { e.DragEffects = files ? DragDropEffects.Copy : DragDropEffects.None; _dropRow = -1; Redraw(); return; }
        e.DragEffects = _dragSource == this ? DragDropEffects.Move : DragDropEffects.Copy;
        var p = e.GetPosition(_body);
        // Auto-scroll near the edges while dragging.
        if (p.Y < 24) ScrollTo(OffsetY - RowH); else if (p.Y > _body.Bounds.Height - 24) ScrollTo(OffsetY + RowH);
        _dropRow = Math.Clamp((int)Math.Round((p.Y + OffsetY) / RowH), 0, View.Rows.Length);
        Redraw();
    }

    void OnDrop(object? s, DragEventArgs e)
    {
        int at = _dropRow; _dropRow = -1;
        var sw = Stopwatch.StartNew();
        if (e.DataTransfer.TryGetValue(TrackIdsFormat) is { } csv && View.IsPlaylist && at >= 0)
        {
            var ids = csv.Split(',').Select(int.Parse).ToList();
            if (_dragSource == this)
            {
                // Reorder: drop position counts rows above it that are not moving.
                var moving = ids.ToHashSet();
                int before = View.Rows.Take(at).Count(id => !moving.Contains(id));
                View.Source.RemoveAll(moving.Contains);
                View.Source.InsertRange(before, ids);
                View.SortField = null;
            }
            else
            {
                int srcPos = View.SortField is null ? at : View.Source.Count;
                View.Source.InsertRange(Math.Min(srcPos, View.Source.Count), ids);
            }
            Rebuild(false);
            ClearSelection(); foreach (var id in ids) SetSel(id, true);
            LastAction = $"dropped {ids.Count} tracks at row {at} ({e.DragEffects}): {sw.ElapsedMilliseconds} ms";
        }
        else if (e.DataTransfer.Contains(DataFormat.File))
            LastAction = $"external file drop onto {Name2} (would add to library / enqueue)";
        Redraw(); Changed?.Invoke();
    }

    // ---------- keyboard ----------
    /// <summary>Focus movement keys (arrows, page, home/end). The bench calls it directly to script a held PageDown.</summary>
    public bool MoveKey(Key key, KeyModifiers mods)
    {
        bool shift = mods.HasFlag(KeyModifiers.Shift), cmd = mods.HasFlag(Cmd);
        int page = Math.Max(1, (int)(_body.Bounds.Height / RowH) - 1);
        int target = key switch
        {
            Key.Down => NextTrackRow(Math.Max(FocusRow, -1) + 1, 1),
            Key.Up => NextTrackRow(Math.Max(FocusRow, 1) - 1, -1),
            Key.PageDown => NextTrackRow(Math.Min(View.Rows.Length - 1, FocusRow + page), 1),
            Key.PageUp => NextTrackRow(Math.Max(0, FocusRow - page), -1),
            Key.Home => NextTrackRow(0, 1),
            Key.End => NextTrackRow(View.Rows.Length - 1, -1),
            _ => -2,
        };
        if (target == -2) return false;
        if (target < 0) return true;
        FocusRow = target;
        if (shift) SelectRange(Anchor < 0 ? target : Anchor, target, cmd);
        else if (!cmd) { ClearSelection(); SetSel(View.Rows[target], true); Anchor = target; }
        EnsureVisible(target); Redraw(); _body.Peer?.OnFocusRowChanged(); Changed?.Invoke();
        return true;
    }

    internal void OnKey(KeyEventArgs e)
    {
        if (MoveKey(e.Key, e.KeyModifiers)) { e.Handled = true; return; }
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift), cmd = e.KeyModifiers.HasFlag(Cmd);
        switch (e.Key)
        {
            case Key.Left: FocusCol = Math.Max(0, FocusCol - 1); EnsureColVisible(FocusCol); break;
            case Key.Right: FocusCol = Math.Min(Columns.Count - 1, FocusCol + 1); EnsureColVisible(FocusCol); break;
            case Key.Space when cmd && View.TrackAt(FocusRow) is { } t: SetSel(t.Id, !Selected[t.Id]); Anchor = FocusRow; break;
            case Key.A when cmd: SelectAll(); LastAction = "select all"; break;
            case Key.Enter: Activate(FocusRow); break;
            case Key.F2: BeginEdit(FocusRow, FocusCol); break;
            case Key.Apps:
            case Key.F10 when shift:
                var m = BodyMenu(); m.Placement = PlacementMode.Pointer; m.Open(_body); break;
            default: return;
        }
        Redraw(); Changed?.Invoke(); e.Handled = true;
    }

    // ---------- pointer (body) ----------
    PointerPressedEventArgs? _press; Point _pressPt; bool _deferSelect, _dragging;
    DispatcherTimer? _slow; int _slowRow = -1, _slowCol = -1;

    internal void OnPressed(PointerPressedEventArgs e)
    {
        CommitEdit();
        _body.Focus();
        var pt = e.GetCurrentPoint(_body);
        int row = RowAt(pt.Position.Y), col = ColAt(pt.Position.X);
        _slow?.Stop();
        if (pt.Properties.IsRightButtonPressed)
        {
            if (row >= 0 && View.TrackAt(row) is { } rt && !Selected[rt.Id]) { ClearSelection(); SetSel(rt.Id, true); FocusRow = Anchor = row; }
            if (col >= 0) FocusCol = col;
            Redraw(); Changed?.Invoke();
            return; // context menu opens from ContextRequested
        }
        if (!pt.Properties.IsLeftButtonPressed || row < 0) return;
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift), cmd = e.KeyModifiers.HasFlag(Cmd);
        if (View.HeaderAt(row) is not null) { SelectGroup(row, cmd); Redraw(); Changed?.Invoke(); return; }
        var t = View.TrackAt(row)!;

        if (col >= 0 && !shift && !cmd)
        {
            var f = Columns[col].F;
            double x = pt.Position.X - ColLeft(col);
            // Rating and love clicks change only that track: selection and focus stay where they were (owner's call).
            if (f.Kind == FieldKind.Rating && x >= 4 && x < 4 + 5 * 13)
            {
                int v = Math.Clamp((int)Math.Ceiling((x - 4) / 6.5), 1, 10);
                t.Rating = t.Rating == v ? 0 : v; t.NotWritten = true; View.Lib.Edited(t, f);
                LastAction = $"rating of track {t.Id} = {t.Rating / 2.0:0.#} stars"; Redraw(); Changed?.Invoke(); return;
            }
            if (f.Kind == FieldKind.Love && x >= 4 && x < 26)
            {
                t.Love = !t.Love; t.NotWritten = true; View.Lib.Edited(t, f);
                LastAction = $"love of track {t.Id} = {t.Love}"; Redraw(); Changed?.Invoke(); return;
            }
        }

        if (e.ClickCount == 2) { Activate(row); return; }
        bool wasOnlyFocus = FocusRow == row && SelectedCount == 1 && Selected[t.Id] && col == FocusCol;
        if (col >= 0) FocusCol = col;
        if (shift) { SelectRange(Anchor < 0 ? row : Anchor, row, cmd); FocusRow = row; }
        else if (cmd) { SetSel(t.Id, !Selected[t.Id]); FocusRow = Anchor = row; }
        else if (Selected[t.Id] && SelectedCount > 1) { _deferSelect = true; FocusRow = Anchor = row; } // keep multi-selection for a drag
        else { ClearSelection(); SetSel(t.Id, true); FocusRow = Anchor = row; }
        _press = e; _pressPt = pt.Position; _dragging = false;
        if (wasOnlyFocus) { _slowRow = row; _slowCol = col; } else _slowRow = -1;
        Redraw(); _body.Peer?.OnFocusRowChanged(); Changed?.Invoke();
    }

    internal void OnMoved(PointerEventArgs e)
    {
        var p = e.GetPosition(_body);
        int row = RowAt(p.Y);
        if (row != HoverRow) { _body.InvalidateRow(HoverRow); HoverRow = row; _body.InvalidateRow(row); }
        if (_press is not null && !_dragging && e.GetCurrentPoint(_body).Properties.IsLeftButtonPressed
            && (Math.Abs(p.X - _pressPt.X) > 4 || Math.Abs(p.Y - _pressPt.Y) > 4) && SelectedCount > 0)
        {
            _dragging = true; _deferSelect = false; _slowRow = -1;
            var press = _press; _press = null;
            StartDrag(press);
        }
    }

    internal void OnReleased(PointerReleasedEventArgs e)
    {
        if (_deferSelect && View.TrackAt(FocusRow) is { } t) { ClearSelection(); SetSel(t.Id, true); Redraw(); Changed?.Invoke(); }
        _deferSelect = false; _press = null;
        if (_slowRow >= 0 && !_dragging)
        {
            // Slow click on the already-focused cell: edit after the double-click interval unless a second click comes.
            int r = _slowRow, c = _slowCol;
            _slow = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(550) };
            _slow.Tick += (_, _) => { _slow!.Stop(); BeginEdit(r, c); };
            _slow.Start();
        }
        _slowRow = -1;
    }

    internal void OnWheel(PointerWheelEventArgs e)
    {
        CommitEdit();
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) || Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y))
        { OffsetX -= (e.Delta.X != 0 ? e.Delta.X : e.Delta.Y) * 60; }
        else { OffsetY -= e.Delta.Y * RowH * 3; UpdateScroll(); Scrolled(); e.Handled = true; return; }
        UpdateScroll(); Redraw(); e.Handled = true;
    }

    // ---------- body ----------
    internal sealed class Body : Control
    {
        readonly TrackGrid _g;
        internal TrackListPeer? Peer;
        public Body(TrackGrid g)
        {
            _g = g; Focusable = true; ClipToBounds = true;
            PointerExited += (_, _) => { InvalidateRow(_g.HoverRow); _g.HoverRow = -1; };
        }
        protected override AutomationPeer OnCreateAutomationPeer() => Peer = new TrackListPeer(this, _g);

        /// <summary>Redraws one row: its row control in row-visual mode, the whole body in one-render mode.</summary>
        internal void InvalidateRow(int r)
        {
            if (Draw.OneRender) { InvalidateVisual(); return; }
            if (r >= 0 && Children.Count > 0 && Children[r % Children.Count] is { } p && p.Row == r) p.InvalidateVisual();
        }

        // Accessibility proxies: one invisible control per visible row (see TrackListAutomation.cs).
        public readonly List<RowProxy> Children = new();
        // V2: any position change re-records a visual's drawing (Bounds and RenderTransform both invalidate it in Avalonia 12.2).
        // So the rows sit still inside one empty strip, and a scroll moves only the strip. Rows move inside it only when
        // they change row or when the strip re-bases, once every StripRows rows.
        sealed class Strip : Control
        {
            public void Add(Control c) { VisualChildren.Add(c); LogicalChildren.Add(c); }
            protected override Size ArrangeOverride(Size s) => s;   // the body arranges the rows; the default would reset them to (0,0) every frame
            // Its peer must not claim the rows: the list peer is their parent for screen readers.
            protected override AutomationPeer OnCreateAutomationPeer() => new StripPeer(this);
            sealed class StripPeer(Control c) : ControlAutomationPeer(c)
            {
                protected override IReadOnlyList<AutomationPeer>? GetChildrenCore() => null;
                protected override bool IsControlElementCore() => false;
                protected override bool IsContentElementCore() => false;
            }
        }
        readonly Strip _strip = new();
        const int StripRows = 256;
        public static bool NoStrip = Environment.GetCommandLineArgs().Contains("--nostrip");
        bool _stripAdded;
        void AddProxy()
        {
            if (!_stripAdded && !NoStrip) { _stripAdded = true; VisualChildren.Add(_strip); LogicalChildren.Add(_strip); }
            var p = new RowProxy(_g); Children.Add(p);
            if (NoStrip) { VisualChildren.Add(p); LogicalChildren.Add(p); } else _strip.Add(p);
        }
        protected override Size MeasureOverride(Size available) { foreach (var c in Children) c.Measure(new Size(available.Width, RowH)); return default; }
        // Proxies are only kept up to date while an automation client has asked for the peer, or the list has focus.
        public bool ProxiesActive => !Draw.OneRender || Peer is not null || IsKeyboardFocusWithin;
        protected override Size ArrangeOverride(Size final)
        {
            if (!ProxiesActive) { foreach (var c in Children) c.IsVisible = false; return final; }
            int first = Math.Max(0, (int)(_g.OffsetY / RowH));
            int count = (int)Math.Ceiling(final.Height / RowH) + 1;
            while (Children.Count < count) AddProxy();
            bool changed = false;
            // Ring: row r always uses proxy r % pool, so a row keeps its visual (and recorded drawing) while it stays in view.
            int pool = Children.Count;
            int origin = NoStrip ? 0 : first - first % StripRows;
            if (!NoStrip) _strip.Arrange(new Rect(0, origin * RowH - _g.OffsetY, final.Width, RowH));
            for (int i = 0; i < pool; i++)
            {
                int row = first + i;
                var p = Children[row % pool];
                bool show = i < count && row < _g.View.Rows.Length;
                int newRow = show ? row : -1;
                if (p.Row != newRow) { changed = true; p.InvalidateVisual(); }
                else if (show && p.Bounds.Width != final.Width) p.InvalidateVisual();   // a resize changes what the row draws
                p.Row = newRow; p.IsVisible = show;
                if (show)
                {
                    p.Measure(new Size(final.Width, RowH));
                    if (NoStrip) p.Arrange(new Rect(0, row * RowH - _g.OffsetY, final.Width, RowH));
                    else p.Arrange(new Rect(0, (row - origin) * RowH, final.Width, RowH));   // same rect while the row stays: no re-record
                }
            }
            if (changed) Peer?.InvalidateRows();
            // Keep real keyboard focus on the focused row's proxy, so the platform focus event announces it.
            if (IsKeyboardFocusWithin)
            {
                var target = Children.OfType<RowProxy>().FirstOrDefault(p => p.IsVisible && p.Row == _g.FocusRow);
                Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (target is not null) { if (!target.IsFocused) target.Focus(NavigationMethod.Directional); } else if (!IsFocused) Focus(); });
            }
            return final;
        }
        protected override void OnPointerPressed(PointerPressedEventArgs e) { base.OnPointerPressed(e); _g.OnPressed(e); }
        protected override void OnPointerMoved(PointerEventArgs e) { base.OnPointerMoved(e); _g.OnMoved(e); }
        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (e.InitialPressMouseButton == MouseButton.Right) { var m = _g.BodyMenu(); m.Placement = PlacementMode.Pointer; m.Open(this); return; }
            _g.OnReleased(e);
        }
        protected override void OnPointerWheelChanged(PointerWheelEventArgs e) { Wake.Active(); base.OnPointerWheelChanged(e); _g.OnWheel(e); }
        protected override void OnKeyDown(KeyEventArgs e) { Wake.Active(); base.OnKeyDown(e); if (!e.Handled) { long t0 = System.Diagnostics.Stopwatch.GetTimestamp(); _g.OnKey(e); Profiler.KeyMs.Enqueue(System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds); } }
        protected override void OnGotFocus(FocusChangedEventArgs e) { base.OnGotFocus(e); InvalidateVisual(); InvalidateArrange(); }
        protected override void OnLostFocus(FocusChangedEventArgs e) { base.OnLostFocus(e); InvalidateVisual(); }

        public override void Render(DrawingContext ctx)
        {
            var sw = Stopwatch.StartNew();
            var g = _g; var size = Bounds.Size;
            ctx.FillRectangle(Draw.Res(this, "K.ContentBg"), new Rect(size));
            if (Draw.OneRender)
            {
                // One draw list for the whole viewport, re-recorded on every scroll frame.
                int first = Math.Max(0, (int)(g.OffsetY / RowH)), last = Math.Min(g.View.Rows.Length - 1, (int)((g.OffsetY + size.Height) / RowH));
                for (int r = first; r <= last; r++) DrawRow(ctx, this, r, r * RowH - g.OffsetY, size.Width);
                if (g._dropRow >= 0) ctx.FillRectangle(Draw.Res(this, "K.ContentFg"), new Rect(0, g._dropRow * RowH - g.OffsetY - 1, size.Width, 2));
            }
            g.RenderAcc += sw.Elapsed.TotalMilliseconds;
        }

        /// <summary>Draws one row at y. Used by the whole-viewport render and by each recycled row visual.</summary>
        internal void DrawRow(DrawingContext ctx, StyledElement res, int r, double y, double width)
        {
            var g = _g; var v = g.View;
            if (r < 0 || r >= v.Rows.Length) return;
            var fg = Draw.Res(res, "K.ContentFg"); var hfg = Draw.Res(res, "K.HighlightFg");
            int colCount = g.Columns.Count;
            int id = v.Rows[r];
            if (id < 0)
            {
                var h = v.Groups[~id];
                // Group header: full width, not scrolled horizontally (MusicBee draws it across the whole list).
                double w = Draw.Text(ctx, h.Text, Draw.Bold, 14, Draw.Res(res, "K.AlbumHeaderFg"), 6, width - 60, y + 2, RowH);
                Draw.Text(ctx, h.Count.ToString(), Draw.Face, 11, Draw.Res(res, "K.ContentFg2"), 12 + w, 50, y + 3, RowH);
                ctx.FillRectangle(Draw.Res(res, "K.ArtistSplitter"), new Rect(w + 44, y + RowH - 7, Math.Max(0, width - w - 50), 1));
                return;
            }
            var t = v.Lib.Tracks[id];
            bool isSel = g.Selected[id];
            if (isSel) ctx.FillRectangle(Draw.Res(res, "K.Highlight"), new Rect(0, y, width, RowH));
            else if (r == g.HoverRow) ctx.FillRectangle(Draw.Res(res, "K.Lowlight"), new Rect(0, y, width, RowH));
            else if (r % 2 == 0) ctx.FillRectangle(Draw.Res(res, "K.ContentAlt"), new Rect(0, y, width, RowH));
            else ctx.FillRectangle(Brushes.Transparent, new Rect(0, y, width, RowH));
            var rowFg = isSel ? hfg : fg;
            var starOn = Draw.Res(res, "K.StarOn"); var starOff = Draw.Res(res, "K.StarOff");
            if (ReferenceEquals(Playback.Playing, t)) Draw.Icon(ctx, Draw.Speaker, rowFg, 3 - g.OffsetX, y + 6, 13);
            if (t.NotWritten) ctx.FillRectangle(Brushes.IndianRed, new Rect(0, y + 4, 2, RowH - 8));
            for (int c = 0; c < colCount; c++)
            {
                double x = g.ColLeft(c), cw = g.ShownWidth(c);
                if (x + cw < 0 || x > width) continue;
                var f = g.Columns[c].F;
                switch (f.Kind)
                {
                    case FieldKind.Rating:
                        for (int s = 0; s < 5; s++)
                        {
                            double sx = x + 4 + s * 13;
                            if (sx + 12 > x + cw) break;
                            Draw.Icon(ctx, Draw.Star, isSel ? new SolidColorBrush(((ISolidColorBrush)hfg).Color, 0.35) : starOff, sx, y + 7, 12);
                            int filled = t.Rating - s * 2;
                            if (filled >= 2) Draw.Icon(ctx, Draw.Star, isSel ? hfg : starOn, sx, y + 7, 12);
                            else if (filled == 1) using (ctx.PushClip(new Rect(sx, y, 6, RowH))) Draw.Icon(ctx, Draw.Star, isSel ? hfg : starOn, sx, y + 7, 12);
                        }
                        break;
                    case FieldKind.Love:
                        if (cw >= 22) Draw.Icon(ctx, Draw.Heart, t.Love ? (isSel ? hfg : Brushes.IndianRed) : Brushes.Transparent, x + 8, y + 6, 14,
                            t.Love ? null : Draw.OutlinePen(isSel ? hfg : starOff));
                        break;
                    default:
                        Draw.Text(ctx, f.Text(t), Draw.Face, 13, rowFg, x + 4, cw - 10, y, RowH, f.Right);
                        break;
                }
            }
            if (r == g.FocusRow && IsKeyboardFocusWithin)
            {
                // Focus cue: dotted row outline plus the focused cell's underline (keyboard column for F2 / screen readers).
                var pen = new Pen(rowFg, 1, new DashStyle([1, 2], 0));
                ctx.DrawRectangle(null, pen, new Rect(0.5, y + 0.5, width - 1, RowH - 1));
                if (g.FocusCol >= 0 && g.FocusCol < colCount) ctx.FillRectangle(rowFg, new Rect(g.ColLeft(g.FocusCol) + 2, y + RowH - 3, g.ShownWidth(g.FocusCol) - 4, 1));
            }
            if (!Draw.OneRender && g._dropRow == r) ctx.FillRectangle(fg, new Rect(0, y, width, 2));
            if (!Draw.OneRender && g._dropRow == v.Rows.Length && r == v.Rows.Length - 1) ctx.FillRectangle(fg, new Rect(0, y + RowH - 2, width, 2));
        }
    }

    // ---------- header ----------
    sealed class HeaderBar : Control
    {
        readonly TrackGrid _g;
        int _resize = -1, _pressCol = -1, _dropAt = -1; double _startX, _startW; bool _moved;
        Point _cur;
        public HeaderBar(TrackGrid g)
        {
            _g = g; Height = HeaderH; ClipToBounds = true;
            PointerExited += (_, _) => { if (_resize < 0) Cursor = Cursor.Default; };
        }

        int BoundaryAt(double px)
        {
            for (int i = 0; i < _g.Columns.Count; i++) { double x = _g.ColLeft(i) + _g.ShownWidth(i); if (Math.Abs(px - x) <= 4) return i; }
            return -1;
        }

        int InsertIndexAt(double px)
        {
            for (int i = 0; i < _g.Columns.Count; i++) if (px < _g.ColLeft(i) + _g.ShownWidth(i) / 2) return i;
            return _g.Columns.Count;
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            var pt = e.GetCurrentPoint(this); if (!pt.Properties.IsLeftButtonPressed) return;
            _g.CommitEdit();
            var p = pt.Position.X; int b = BoundaryAt(p);
            if (b >= 0 && e.ClickCount == 2) { _g.AutoSize(b); _g.UpdateScroll(); _g.Redraw(); return; }
            if (b >= 0) { _resize = b; _startX = p; _startW = _g.Columns[b].Width; e.Pointer.Capture(this); return; }
            _pressCol = _g.ColAt(p); _startX = p; _moved = false; e.Pointer.Capture(this);
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            var p = e.GetPosition(this); _cur = p;
            if (_resize >= 0)
            {
                _g.Columns[_resize].Width = Math.Max(24, _startW + (p.X - _startX) / _g.Scale);
                _g.UpdateScroll(); _g.Redraw(); return;
            }
            if (_pressCol >= 0)
            {
                if (Math.Abs(p.X - _startX) > 5) _moved = true;
                if (_moved) { _dropAt = InsertIndexAt(p.X); InvalidateVisual(); }
                return;
            }
            Cursor = BoundaryAt(p.X) >= 0 ? new Cursor(StandardCursorType.SizeWestEast) : Cursor.Default;
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton == MouseButton.Right) { var m = _g.ColumnMenu(); m.Placement = PlacementMode.Pointer; m.Open(this); return; }
            if (_pressCol >= 0)
            {
                if (_moved) _g.MoveColumn(_pressCol, _dropAt);
                else _g.SortBy(_g.Columns[_pressCol].F);
            }
            _resize = _pressCol = _dropAt = -1; _moved = false; e.Pointer.Capture(null); InvalidateVisual();
        }

        public override void Render(DrawingContext ctx)
        {
            ctx.FillRectangle(Draw.Res(this, "K.ListHeaderBg"), new Rect(Bounds.Size));
            var fg = Draw.Res(this, "K.ListHeaderFg"); var gl = Draw.Res(this, "K.GridLine");
            for (int i = 0; i < _g.Columns.Count; i++)
            {
                var c = _g.Columns[i]; double x = _g.ColLeft(i), w = _g.ShownWidth(i);
                if (x + w < 0 || x > Bounds.Width) continue;
                bool sorted = _g.View.SortField == c.F;
                Draw.Text(ctx, c.F.Caption, Draw.Face, 13, fg, x + 6, w - (sorted ? 22 : 10), 0, Bounds.Height, c.F.Right && !sorted);
                if (sorted)
                {
                    var m = _g.View.SortDescending ? Matrix.CreateScale(1, -1) * Matrix.CreateTranslation(0, 4) : Matrix.Identity;
                    using (ctx.PushTransform(m * Matrix.CreateTranslation(x + w - 14, Bounds.Height / 2 - 2))) ctx.DrawGeometry(fg, null, Draw.Arrow);
                }
                ctx.FillRectangle(gl, new Rect(x + w - 1, 5, 1, Bounds.Height - 10));
            }
            ctx.FillRectangle(gl, new Rect(0, Bounds.Height - 1, Bounds.Width, 1));
            if (_moved && _pressCol >= 0)
            {
                // Column being moved follows the pointer; a bar marks where it will land.
                var c = _g.Columns[_pressCol]; double w = _g.ShownWidth(_pressCol);
                var ghost = new Rect(_cur.X - w / 2, 0, w, Bounds.Height);
                ctx.FillRectangle(new SolidColorBrush(Colors.Gray, 0.25), ghost);
                Draw.Text(ctx, c.F.Caption, Draw.Face, 13, fg, ghost.X + 6, w - 10, 0, Bounds.Height);
                double bx = _dropAt < _g.Columns.Count ? _g.ColLeft(_dropAt) : _g.ColLeft(_g.Columns.Count - 1) + _g.ShownWidth(_g.Columns.Count - 1);
                ctx.FillRectangle(fg, new Rect(bx - 1, 0, 2, Bounds.Height));
            }
        }
    }
}
