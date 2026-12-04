// PROTOTYPE: baseline for comparison only: the main-window prototype's list (ListBox + VirtualizingStackPanel,
// one drawn row control per realised item). Run with --baseline.
using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace KitaraProto;

public sealed record BRow(string? Header, Track? Track, int Index);

public sealed class BaselineList : DockPanel
{
    readonly ListBox _list;
    readonly List<Column> _cols;
    public double BuildMs;
    readonly List<double> _render = new();
    internal static List<double>? RenderSink;

    public BaselineList(Library lib)
    {
        var sw = Stopwatch.StartNew();
        var v = new TrackView(lib, Enumerable.Range(0, lib.Tracks.Count).ToList(), false) { Group = GroupBy.Album };
        v.Build();
        var rows = new List<BRow>(v.Rows.Length);
        int i = 0;
        foreach (var id in v.Rows) rows.Add(id < 0 ? new BRow(v.Groups[~id].Text, null, 0) : new BRow(null, lib.Tracks[id], i++));
        _cols = new[] { "TrackNo", "Title", "Artist", "Album", "Year", "Genre", "Time", "Plays" }.Select(f => new Column { F = Fields.Get(f), Width = Fields.Get(f).DefaultWidth }).ToList();
        _list = new ListBox
        {
            Classes = { "plain" }, SelectionMode = SelectionMode.Multiple,
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
            ItemTemplate = new FuncDataTemplate<BRow>((_, _) => new BRowView(_cols)),
            ItemsSource = rows,
        };
        Children.Add(_list);
        BuildMs = sw.Elapsed.TotalMilliseconds;
    }

    public async Task<string> ScrollBench(double seconds)
    {
        var sv = _list.GetVisualDescendants().OfType<ScrollViewer>().First();
        var top = TopLevel.GetTopLevel(this)!;
        var frames = new List<double>(); var jump = new List<double>(); RenderSink = _render; _render.Clear();
        var tcs = new TaskCompletionSource(); TimeSpan? start = null, prev = null; var rng = new Random(1);
        long mem0 = GC.GetTotalMemory(true);
        void Tick(TimeSpan ts)
        {
            start ??= ts;
            double t = (ts - start.Value).TotalSeconds;
            if (prev is { } p) (t <= seconds / 2 ? frames : jump).Add((ts - p).TotalMilliseconds);
            prev = ts;
            if (t >= seconds) { tcs.SetResult(); return; }
            double max = sv.Extent.Height - sv.Viewport.Height;
            sv.Offset = new Vector(0, t < seconds / 2 ? Math.Min(max, sv.Offset.Y + 3000 / 60.0) : rng.NextDouble() * max);
            top.RequestAnimationFrame(Tick);
        }
        top.RequestAnimationFrame(Tick);
        await tcs.Task;
        RenderSink = null;
        // Row renders are summed per frame in the custom list; here each row renders separately, so sum is not comparable: report frames only.
        return MainWindow.Report($"BASELINE ListBox, {_list.ItemCount} rows, FLING", frames, [], 0) + Environment.NewLine
             + MainWindow.Report($"BASELINE ListBox, {_list.ItemCount} rows, RANDOM JUMP", jump, [], GC.GetTotalMemory(false) - mem0);
    }
}

sealed class BRowView : Control
{
    readonly List<Column> _cols;
    public BRowView(List<Column> cols) { _cols = cols; Height = TrackGrid.RowH; }
    protected override void OnDataContextChanged(EventArgs e) { base.OnDataContextChanged(e); InvalidateVisual(); }
    public override void Render(DrawingContext ctx)
    {
        ctx.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (DataContext is not BRow row) return;
        var fg = Draw.Res(this, "K.ContentFg");
        if (row.Header is not null) { Draw.Text(ctx, row.Header, Draw.Bold, 14, Draw.Res(this, "K.AlbumHeaderFg"), 6, Bounds.Width - 20, 2, Bounds.Height); return; }
        if (row.Index % 2 == 0) ctx.FillRectangle(Draw.Res(this, "K.ContentAlt"), new Rect(Bounds.Size));
        double x = TrackGrid.Indent;
        foreach (var c in _cols) { Draw.Text(ctx, c.F.Text(row.Track!), Draw.Face, 13, fg, x + 4, c.Width - 10, 0, Bounds.Height, c.F.Right); x += c.Width; }
    }
}
