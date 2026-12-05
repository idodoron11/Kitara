// PROTOTYPE: test window. Library list (left) and a playlist (right, drop target, manual order).
// The bottom lines print the full list state after every action (prototype rule: surface the state).
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;

namespace KitaraProto;

public sealed class MainWindow : Window
{
    Library _lib = null!;
    Task _warm = Task.CompletedTask; double _warmMs;
    TrackGrid? _left, _right;
    Control? _baseline;
    readonly TextBlock _state = new() { FontSize = 12, Margin = new Thickness(8, 2), TextWrapping = TextWrapping.NoWrap };
    readonly TextBlock _a11y = new() { FontSize = 12, Margin = new Thickness(8, 0, 8, 4), Opacity = 0.75 };
    readonly Border _host = new();
    double _genMs;

    public MainWindow()
    {
        Title = "PROTOTYPE Kitara track list";
        Width = 1280; Height = 800; Position = new PixelPoint(40, 40);

        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(6) };
        foreach (var n in new[] { 1_000, 100_000, 200_000, 500_000 })
        {
            var b = new Button { Content = n >= 1000 ? $"{n / 1000}k tracks" : $"{n}" };
            b.Click += (_, _) => Load(n);
            bar.Children.Add(b);
        }
        var theme = new Button { Content = "Light / Dark" };
        theme.Click += (_, _) => Application.Current!.RequestedThemeVariant = Application.Current.ActualThemeVariant == ThemeVariant.Dark ? ThemeVariant.Light : ThemeVariant.Dark;
        var bench = new Button { Content = "Scroll benchmark (5 s)" };
        bench.Click += async (_, _) => { if (_left is not null) { var r = await ScrollBench(_left, 5); _left.LastAction = r.Split('\n')[0]; ShowState(); } };
        bar.Children.Add(theme); bar.Children.Add(bench);
        bar.Children.Add(new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7, Margin = new Thickness(8, 0),
            Text = "Right-click header: columns, fit to width. Right-click list: grouping. Drag header to reorder, click to sort. Drag rows to the playlist.",
        });

        var dock = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top); dock.Children.Add(bar);
        var status = new StackPanel { Children = { _state, _a11y } };
        DockPanel.SetDock(status, Dock.Bottom); dock.Children.Add(status);
        dock.Children.Add(_host);
        Content = dock;
        this[!BackgroundProperty] = this.GetResourceObservable("K.Window").ToBinding();

        TrackListPeer.FocusMoved += a => _a11y.Text = $"Screen reader would hear: \"{a}\"";
        Load(Program.Opts.Tracks);
        if (Program.Opts.Bench is { } dir) Opened += async (_, _) => await RunBench(dir);
        var kc = Array.IndexOf(Environment.GetCommandLineArgs(), "--kerncheck");
        if (kc > 0) Opened += (_, _) =>
        {
            var strs = _lib.Tracks.SelectMany(t => Fields.All.Where(f => f.Kind == FieldKind.Text || f.Kind == FieldKind.Number || f.Kind == FieldKind.Time || f.Kind == FieldKind.Date).Select(f => f.Text(t)))
                .Concat(Fields.All.Select(f => f.Caption)).Concat(_lib.Tracks.Select(t => $"{t.AlbumArtist} – {t.Album}"));
            File.WriteAllText(Environment.GetCommandLineArgs()[kc + 1], Draw.KernCheck(strs));
            Close();
        };
    }

    void Load(int n)
    {
        var sw = Stopwatch.StartNew();
        _lib = Library.Generate(n);
        _genMs = sw.Elapsed.TotalMilliseconds;
        if (Program.Opts.Baseline)
        {
            _baseline = new BaselineList(_lib);
            _host.Child = _baseline;
            _state.Text = $"BASELINE ListBox + VirtualizingStackPanel, {n} tracks";
            return;
        }
        var lv = new TrackView(_lib, Enumerable.Range(0, _lib.Tracks.Count).ToList(), false) { Group = GroupBy.Album };
        _left = new TrackGrid("Library", lv, ["TrackNo", "Title", "Artist", "Album", "Year", "Genre", "Time", "Rating", "Love", "Plays"]);
        var pv = new TrackView(_lib, _lib.Tracks.Take(12).Select(t => t.Id).ToList(), true);
        _right = new TrackGrid("Playlist", pv, ["TrackNo", "Title", "Artist", "Time"]) { };
        _left.Rebuild(); _right.Rebuild();
        if (!Environment.GetCommandLineArgs().Contains("--nowarm")) { var ws = Stopwatch.StartNew(); _warm = _lib.WarmUp().ContinueWith(_ => _warmMs = ws.Elapsed.TotalMilliseconds); }
        _left.LastAction = $"generated {n} tracks in {_genMs:0} ms; grouped by album in {lv.LastBuildMs:0} ms";
        _left.Changed += ShowState; _right.Changed += ShowState;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("3*,4,*") };
        Grid.SetColumn(_right, 2);
        // Resizable things show a resize cursor on hover (owner's rule); set it explicitly rather than trusting the theme.
        var split = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, Cursor = new Cursor(StandardCursorType.SizeWestEast), Background = Brushes.Transparent };
        Grid.SetColumn(split, 1);
        grid.Children.Add(_left); grid.Children.Add(split); grid.Children.Add(_right);
        _host.Child = grid;
        ShowState();
        // --profile-dump FILE: profile real input (e.g. FrameProbe's PageDown run) from the first key until the window closes.
        var args = Environment.GetCommandLineArgs(); int di = Array.IndexOf(args, "--profile-dump");
        if (di >= 0 && di + 1 < args.Length)
        {
            string file = args[di + 1]; Profiler.Snap? snap = null; int keys = 0;
            AddHandler(KeyDownEvent, (_, _) => { keys++; if (snap is null) { Profiler.Reset(); snap = Profiler.Take(); } }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            Closing += (_, _) => { if (snap is not null) File.AppendAllText(file, $"--- {keys} keys{Environment.NewLine}{Profiler.Report(snap)}{Environment.NewLine}"); };
        }
    }

    void ShowState()
    {
        if (_left is null || _right is null) return;
        string S(TrackGrid g)
        {
            var v = g.View; var ft = v.TrackAt(g.FocusRow);
            return $"{g.Name2}: {v.Rows.Length} rows ({v.Groups.Count} groups), selected {g.SelectedCount}, focus row {g.FocusRow} col {(g.FocusCol >= 0 && g.FocusCol < g.Columns.Count ? g.Columns[g.FocusCol].F.Caption : "-")}" +
                   $"{(ft is null ? "" : $" [{ft.Title}]")}, sort {(v.SortField is null ? "natural" : v.SortField.Caption + (v.SortDescending ? "↓" : "↑"))}, group {v.Group}, fit {(g.FitToWidth ? "on" : "off")}, cols [{string.Join(",", g.Columns.Select(c => c.F.Id))}]";
        }
        var last = _left.LastAction != "" ? _left.LastAction : _right.LastAction;
        _state.Text = $"{S(_left)}\n{S(_right)}\nlast: {last}   |   playing: {(Playback.Playing is { } p ? $"{p.Artist} – {p.Title}" : "-")}";
    }

    // ---------- benchmark ----------
    // Auto-size must fit the widest value of ALL rows, not the drawn ones: compare with a brute-force max.
    static IEnumerable<string> AutoSizeCheck(TrackGrid g)
    {
        var res = new List<string>();
        foreach (var id in new[] { "Title", "Artist", "Album", "Path" })
        {
            var f = Fields.Get(id);
            int i = g.Columns.FindIndex(c => c.F == f);
            if (i < 0) { g.ToggleColumn(f); i = g.Columns.Count - 1; }
            g.ScrollTo(0);
            double Truth() { double w = Draw.Measure(f.Caption) + 24; foreach (var t in g.View.Lib.Tracks) w = Math.Max(w, Draw.Measure(f.Text(t)) + 14); return Math.Min(w, 600); }
            var sw = Stopwatch.StartNew(); g.AutoSize(i); double first = sw.Elapsed.TotalMilliseconds;
            double got = g.Columns[i].Width;
            sw.Restart(); g.AutoSize(i); double again = sw.Elapsed.TotalMilliseconds;
            double want = Truth();
            res.Add($"autosize {id}: width {got:0.0}, widest of all rows {want:0.0}, {(Math.Abs(got - want) < 0.01 ? "OK" : "WRONG")}; first {first:0.0} ms, repeat {again:0.0} ms [{Library.LastStats}]");
        }
        // After a sort and after a tag edit that makes a value longer (and one that shortens the widest back).
        var title = Fields.Get("Title"); int ti = g.Columns.FindIndex(c => c.F == title);
        g.SortBy(title); g.ScrollTo(0); g.AutoSize(ti);
        res.Add($"autosize Title after sort: {g.Columns[ti].Width:0.0}");
        var tr = g.View.Lib.Tracks[g.View.Lib.Tracks.Count / 3]; string old = tr.Title;
        tr.Title = "A much much longer title than any other title in the whole library, edited"; g.View.Lib.Edited(tr, title);
        g.AutoSize(ti); double longer = g.Columns[ti].Width;
        tr.Title = old; g.View.Lib.Edited(tr, title); g.AutoSize(ti); double back = g.Columns[ti].Width;
        res.Add($"autosize Title after an edit to a longer value: {longer:0.0} (expect 600 cap or more than before), after the edit is undone: {back:0.0}");
        return res;
    }

    async Task<string> ScrollBench(TrackGrid g, double seconds)
    {
        var top = GetTopLevel(this)!;
        var frames = new List<double>(); var jump = new List<double>(); g.RenderMs.Clear(); g.RecordRender = true; int flingRenders = -1;
        double speed = 3000; // px per second, a fast fling
        var tcs = new TaskCompletionSource();
        TimeSpan? start = null, prev = null;
        long mem0 = GC.GetTotalMemory(true);
        var rng = new Random(1);
        Profiler.Reset(); var snap = Profiler.Take(); string flingProfile = "";
        void Tick(TimeSpan ts)
        {
            start ??= ts;
            double t = (ts - start.Value).TotalSeconds;
            if (prev is { } p) (t <= seconds / 2 ? frames : jump).Add((ts - p).TotalMilliseconds);
            prev = ts;
            g.RenderMs.Add(g.RenderAcc); g.RenderAcc = 0;   // drawing time of the previous frame
            if (t >= seconds) { tcs.SetResult(); return; }
            if (t > seconds / 2 && flingRenders < 0) { flingRenders = g.RenderMs.Count; flingProfile = Profiler.Report(snap); Profiler.Reset(); snap = Profiler.Take(); }
            // first half: continuous fling; second half: a random jump every frame (worst case, all new text)
            if (t < seconds / 2) g.ScrollTo(g.OffsetY + speed / 60.0);
            else g.ScrollTo(rng.NextDouble() * g.View.Rows.Length * TrackGrid.RowH);
            top.RequestAnimationFrame(Tick);
        }
        top.RequestAnimationFrame(Tick);
        await tcs.Task;
        g.RecordRender = false;
        string jumpProfile = Profiler.Report(snap);
        long mem1 = GC.GetTotalMemory(false);
        var what = $"{(Draw.OneRender ? "ONE RENDER" : "ROW VISUALS")}, {(Draw.CacheText ? "text cache on" : "text cache OFF")}, {g.Name2} custom list, {g.View.Rows.Length} rows, a11y proxies {(g._body.ProxiesActive ? "active" : "idle")}";
        return Report(what + ", FLING 3000 px/s", frames, g.RenderMs.Take(flingRenders).ToList(), mem1 - mem0) + Environment.NewLine + flingProfile + Environment.NewLine
             + Report(what + ", RANDOM JUMP every frame", jump, g.RenderMs.Skip(flingRenders).ToList(), mem1 - mem0) + Environment.NewLine + jumpProfile;
    }

    /// <summary>Session 3: a held PageDown through the real key path (focus, selection, status text), one key per frame.</summary>
    async Task<string> PageBench(TrackGrid g, double seconds)
    {
        var top = GetTopLevel(this)!;
        var frames = new List<double>(); g.RenderMs.Clear(); g.RecordRender = true;
        var tcs = new TaskCompletionSource();
        TimeSpan? start = null, prev = null;
        long mem0 = GC.GetTotalMemory(true);
        g.FocusRow = g.Anchor = 1; g.ScrollTo(0);
        int rows = (int)(seconds * 60 * 25), complex = 0, tracks = 0;   // what the held PageDown will page through
        for (int r = 0; r < Math.Min(rows, g.View.Rows.Length); r++) if (g.View.TrackAt(r) is { } tr) { tracks++; if (tr.Title.Any(c => c >= 0x590)) complex++; }
        Profiler.Reset(); var snap = Profiler.Take();
        void Tick(TimeSpan ts)
        {
            start ??= ts;
            if (prev is { } p) frames.Add((ts - p).TotalMilliseconds);
            prev = ts;
            g.RenderMs.Add(g.RenderAcc); g.RenderAcc = 0;
            if ((ts - start.Value).TotalSeconds >= seconds) { tcs.SetResult(); return; }
            if (g.FocusRow >= g.View.Rows.Length - 2) g.MoveKey(Key.Home, KeyModifiers.None);
            else g.MoveKey(Key.PageDown, KeyModifiers.None);
            top.RequestAnimationFrame(Tick);
        }
        top.RequestAnimationFrame(Tick);
        await tcs.Task;
        g.RecordRender = false;
        string profile = Profiler.Report(snap);
        var what = $"{(Draw.ShapedOnly ? "SHAPED TEXT (session 2 path)" : "GLYPH TABLE TEXT")}, {g.Name2} custom list, {g.View.Rows.Length} rows, PAGEDOWN every frame from the top ({complex} of the first {tracks} tracks have a Hebrew title)";
        return Report(what, frames, g.RenderMs, GC.GetTotalMemory(false) - mem0) + Environment.NewLine + profile;
    }

    public static string Report(string what, List<double> frames, List<double> render, long memDelta)
    {
        string P(List<double> l, double q) { if (l.Count == 0) return "-"; var s = l.OrderBy(x => x).ToList(); return s[Math.Min(s.Count - 1, (int)(q * s.Count))].ToString("0.0"); }
        double under = frames.Count == 0 ? 0 : 100.0 * frames.Count(f => f < 16.7 + 1.0) / frames.Count;
        return $"{what}: {frames.Count} frames, {under:0.0}% under 16.7 ms (+1 ms vsync jitter); frame interval p50 {P(frames, .5)} p95 {P(frames, .95)} p99 {P(frames, .99)} max {P(frames, 1)} ms;\n" +
               $"  list render() p50 {P(render, .5)} p95 {P(render, .95)} max {P(render, 1)} ms; managed memory delta {memDelta / 1048576.0:0.0} MB";
    }

    async Task RunBench(string dir)
    {
        Directory.CreateDirectory(dir);
        await Task.Delay(1500);
        var lines = new List<string> { $"PROTOTYPE track-list bench, {DateTime.Now:yyyy-MM-dd HH:mm}, {Environment.OSVersion}, {Environment.ProcessorCount} cores, window {Bounds.Width}x{Bounds.Height}, tracks {_lib.Tracks.Count}, generate {_genMs:0} ms" };
        if (_baseline is BaselineList bl)
        {
            lines.Add($"baseline build (flatten + ItemsSource) {bl.BuildMs:0} ms");
            lines.Add(await bl.ScrollBench(Program.Opts.BenchSeconds));
        }
        else if (_left is { } g)
        {
            var v = g.View;
            double T(Action a) { var sw = Stopwatch.StartNew(); a(); return sw.Elapsed.TotalMilliseconds; }
            lines.Add($"group by album (initial, ranks cold): {v.LastBuildMs:0} ms");
            await _warm;
            lines.Add(_warmMs > 0 ? $"background rank warm-up, all {Fields.All.Length} fields, after the first build: {_warmMs:0} ms (the sorts below are warm)" : "no warm-up (--nowarm): the first sort per field builds its ranks");
            lines.Add($"sort Artist asc, grouped (ranks cold): {T(() => g.SortBy(Fields.Get("Artist"))):0} ms");
            lines.Add($"sort Artist desc, grouped (ranks warm): {T(() => g.SortBy(Fields.Get("Artist"))):0} ms");
            v.Group = GroupBy.None;
            lines.Add($"sort Title asc, ungrouped (ranks cold): {T(() => g.SortBy(Fields.Get("Title"))):0} ms");
            lines.Add($"sort Title desc, ungrouped (ranks warm): {T(() => g.SortBy(Fields.Get("Title"))):0} ms");
            lines.Add($"sort Artist asc, ungrouped (ranks warm): {T(() => g.SortBy(Fields.Get("Artist"))):0} ms");
            // V2: a tag edit updates only its field's ranks in place.
            var t0 = _lib.Tracks[_lib.Tracks.Count / 2]; var title = Fields.Get("Title"); var aa = Fields.Get("AlbumArtist");
            double e1 = T(() => { t0.Title = "Zz new title " + Environment.TickCount; _lib.Edited(t0, title); });
            v.SortField = null;
            lines.Add($"edit Title to a new value: {e1:0.0} ms; then sort Title asc, ungrouped: {T(() => g.SortBy(title)):0} ms");
            double e2 = T(() => { t0.AlbumArtist = "Aaa new album artist"; _lib.Edited(t0, aa); });
            v.Group = GroupBy.Album; v.SortField = null;
            lines.Add($"edit Album Artist to a new value: {e2:0.0} ms; then sort Artist asc, grouped (natural order rebuilt): {T(() => g.SortBy(Fields.Get("Artist"))):0} ms");
            v.Group = GroupBy.None;
            _lib.Version++;
            lines.Add($"sort Artist after rebuilding every rank (V1's behaviour after any edit): {T(() => g.SortBy(Fields.Get("Artist"))):0} ms");
            lines.Add($"select all: {T(() => { g.SelectAll(); g.Redraw(); }):0.0} ms");
            g.ClearSelection();
            v.Group = GroupBy.Album; v.SortField = null; g.Rebuild();
            lines.Add($"back to grouped natural order: {v.LastBuildMs:0} ms");
            lines.AddRange(AutoSizeCheck(g));
            if (Program.Opts.A11y) { g.FocusRow = 1; g.FocusList(); }
            await Task.Delay(300);
            lines.Add(await ScrollBench(g, Program.Opts.BenchSeconds));
            await Task.Delay(300);
            lines.Add(await PageBench(g, Program.Opts.BenchSeconds / 2));
            g.ScrollTo(40 * TrackGrid.RowH); await Task.Delay(300);
            await Shot(Path.Combine(dir, "hebrew.png"));               // the top of the list: Hebrew rows
            g.ScrollTo(g.View.Rows.Length / 2 * TrackGrid.RowH); await Task.Delay(300);
            await Shot(Path.Combine(dir, "light.png"));
            Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
            await Task.Delay(400);
            await Shot(Path.Combine(dir, "dark.png"));
        }
        lines.Add($"process working set {Process.GetCurrentProcess().WorkingSet64 / 1048576} MB");
        lines.Add($"wake flags: [{Wake.Flags}]; " + string.Join("; ", Wake.Log));
        lines.Add("threads: " + string.Join(", ", Wake.ThreadDescriptions().Select(t => $"{t.id}{(t.id == Profiler.UiTid ? "(UI)" : t.id == Profiler.RenderTid ? "(render)" : "")} {t.name}")));
        var name = Program.Opts.Baseline ? "bench-baseline.txt" : "bench.txt";
        File.WriteAllLines(Path.Combine(dir, name), lines);
        Close();
    }

    async Task Shot(string path)
    {
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        var px = new PixelSize((int)Bounds.Width, (int)Bounds.Height);
        using var bmp = new RenderTargetBitmap(px);
        bmp.Render(this);
        bmp.Save(path);
    }
}
