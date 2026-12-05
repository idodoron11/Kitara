// PROTOTYPE: where a scroll frame's time goes. Listens to Avalonia's own diagnostic meters
// (enabled by the AppContext switch in the csproj) and snapshots the GC around a benchmark phase.
using System.Collections.Concurrent;
using System.Diagnostics.Metrics;

namespace KitaraProto;

public static class Profiler
{
    static readonly string[] Names =
    [
        "avalonia.ui.input.time", "avalonia.ui.measure.time", "avalonia.ui.arrange.time", "avalonia.ui.render.time",
        "avalonia.comp.update.time", "avalonia.comp.render.time",
    ];
    static readonly ConcurrentDictionary<string, ConcurrentQueue<double>> _samples = new();
    static MeterListener? _listener;

    [System.Runtime.InteropServices.DllImport("kernel32")] static extern uint GetCurrentThreadId();
    // Windows: the OS thread id (matches ProcessThread.Id); elsewhere kernel32 is missing, so the managed id stands in.
    static uint Tid() => OperatingSystem.IsWindows() ? GetCurrentThreadId() : (uint)Environment.CurrentManagedThreadId;
    public static volatile uint UiTid, RenderTid;
    // --rtprio: raise the compositor's render thread (it gets no foreground boost, unlike a GDI app's UI thread).
    public static ThreadPriority? RenderPriority = Environment.GetCommandLineArgs().Contains("--rtprio") ? ThreadPriority.Highest : null;

    public static void Start()
    {
        UiTid = Tid();
        if (Environment.GetCommandLineArgs().Contains("--allocs")) _alloc = new AllocListener();
        foreach (var n in Names) _samples[n] = new();
        _listener = new MeterListener();
        _listener.InstrumentPublished = (inst, l) => { if (inst.Meter.Name == "Avalonia.Diagnostic.Meter" && _samples.ContainsKey(inst.Name)) l.EnableMeasurementEvents(inst); };
        _listener.SetMeasurementEventCallback<double>((inst, v, _, _) => { if (inst.Name.StartsWith("avalonia.comp") && RenderTid != Tid()) { RenderTid = Tid(); if (RenderPriority is { } pr) Thread.CurrentThread.Priority = pr; Wake.OnThread("render"); } if (_samples.TryGetValue(inst.Name, out var q)) q.Enqueue(v); });
        _listener.Start();
    }

    public sealed record Snap(int G0, int G1, int G2, TimeSpan Pause, long Alloc, DateTime At, Dictionary<int, double> ThreadMs);
    public static Snap Take() => new(GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2), GC.GetTotalPauseDuration(), GC.GetTotalAllocatedBytes(), DateTime.UtcNow, Threads());
    static Dictionary<int, double> Threads()
    {
        var d = new Dictionary<int, double>();
        foreach (System.Diagnostics.ProcessThread t in System.Diagnostics.Process.GetCurrentProcess().Threads)
            try { d[t.Id] = t.TotalProcessorTime.TotalMilliseconds; } catch { }
        return d;
    }

    public static readonly ConcurrentQueue<double> KeyMs = new();
    public static void Reset() { KeyMs.Clear(); foreach (var q in _samples.Values) q.Clear(); Allocs.Clear(); Draw.RowRenders = Draw.CacheHits = Draw.CacheMisses = Draw.GlyphMisses = 0; Draw.GlyphTable.WordShapes = 0; }

    // Sampled allocations by type (the runtime reports roughly one event per 100 KB allocated).
    public static readonly ConcurrentDictionary<string, long> Allocs = new();
    sealed class AllocListener : System.Diagnostics.Tracing.EventListener
    {
        protected override void OnEventSourceCreated(System.Diagnostics.Tracing.EventSource src)
        {
            if (src.Name == "Microsoft-Windows-DotNETRuntime") EnableEvents(src, System.Diagnostics.Tracing.EventLevel.Verbose, (System.Diagnostics.Tracing.EventKeywords)0x1);
        }
        protected override void OnEventWritten(System.Diagnostics.Tracing.EventWrittenEventArgs e)
        {
            if (!e.EventName!.StartsWith("GCAllocationTick") || e.Payload is null) return;
            int i = e.PayloadNames!.IndexOf("TypeName"), a = e.PayloadNames.IndexOf("AllocationAmount64");
            if (i >= 0) Allocs.AddOrUpdate(e.Payload[i] as string ?? "?", Convert.ToInt64(e.Payload[a]), (_, v) => v + Convert.ToInt64(e.Payload[a]));
        }
    }
    static AllocListener? _alloc;

    /// <summary>One line per meter (count, p50, p95, max, total ms per second) plus GC activity since <paramref name="s0"/>.</summary>
    public static string Report(Snap s0)
    {
        var s1 = Take();
        double secs = Math.Max(0.001, (s1.At - s0.At).TotalSeconds);
        var lines = new List<string>();
        foreach (var n in Names)
        {
            var l = _samples[n].ToArray(); Array.Sort(l);
            if (l.Length == 0) { lines.Add($"    {n[9..],-18} -"); continue; }
            double P(double q) => l[Math.Min(l.Length - 1, (int)(q * l.Length))];
            lines.Add($"    {n[9..],-18} n {l.Length,5}  p50 {P(.5),6:0.00}  p95 {P(.95),6:0.00}  max {l[^1],7:0.00}  busy {l.Sum() / secs,6:0.0} ms/s");
        }
        lines.Add($"    GC gen0 {s1.G0 - s0.G0}, gen1 {s1.G1 - s0.G1}, gen2 {s1.G2 - s0.G2}; pause {(s1.Pause - s0.Pause).TotalMilliseconds:0.0} ms; allocated {(s1.Alloc - s0.Alloc) / 1048576.0 / secs:0.0} MB/s");
        // CPU per OS thread during the phase, busiest first (ms of CPU per second of wall time).
        var cpu = s1.ThreadMs.Select(kv => (id: kv.Key, ms: (kv.Value - s0.ThreadMs.GetValueOrDefault(kv.Key)) / secs)).Where(x => x.ms > 5).OrderByDescending(x => x.ms).ToList();
        var names = Wake.ThreadDescriptions().ToDictionary(x => (int)x.id, x => x.name);
        string Label(int id) => id == UiTid ? "UI" : id == RenderTid ? "render" : names.TryGetValue(id, out var nm) && nm.Length > 3 && !nm.StartsWith(" ") ? $"{id}:{nm.Split(' ')[0]}" : id.ToString();
        lines.Add($"    CPU {cpu.Sum(x => x.ms):0} ms/s total: " + string.Join(", ", cpu.Take(8).Select(x => $"{Label(x.id)} {x.ms:0}")));
        int frames = Math.Max(1, _samples["avalonia.ui.render.time"].Count);
        lines.Add($"    per frame: {(double)Draw.RowRenders / frames:0.0} row renders, {(double)(Draw.CacheMisses - Draw.GlyphMisses) / frames:0.0} text shapings, {(double)Draw.GlyphMisses / frames:0.0} glyph runs built, {(double)Draw.CacheHits / frames:0.0} cache hits, {(double)Draw.GlyphTable.WordShapes / frames:0.00} word shapings, {Draw.GlyphTable.WordCount} words cached");
        if (!KeyMs.IsEmpty) { var k = KeyMs.ToArray(); Array.Sort(k); lines.Add($"    key handler (incl. status text): n {k.Length}  p50 {k[k.Length / 2]:0.00}  p95 {k[(int)(k.Length * .95)]:0.00}  max {k[^1]:0.00} ms"); }
        if (_alloc is not null)
            lines.Add("    allocs: " + string.Join(", ", Allocs.OrderByDescending(kv => kv.Value).Take(10).Select(kv => $"{kv.Key.Split('.')[^1]} {kv.Value / 1048576.0 / secs:0.0}")) + " MB/s");
        return string.Join(Environment.NewLine, lines);
    }
}
