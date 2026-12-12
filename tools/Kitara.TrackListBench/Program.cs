using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.App;
using Kitara.App.Controls.TrackList;

namespace Kitara.TrackListBench;

/// <summary>
/// Developer tool, not shipped: starts Kitara's own App over a Library folder (normally one made by
/// tools/Kitara.LibraryGen), measures the time from process start to the first frame with a filled
/// track list, then scrolls by script through the real scroll path, 5 s per phase, and reports
/// frames, allocation, garbage collections and row draws per phase (Track list prototype V2's
/// in-app bench: fling at 3,000 px/s, a random jump every frame, a page down every frame).
/// A warm-up phase of random jumps runs first and is reported on its own: it takes the one-off
/// costs (fallback fonts loaded for the first time, caches filling), so the phases after it show
/// the cost per frame.
/// </summary>
/// <remarks>
/// <c>Kitara.TrackListBench &lt;library folder&gt; &lt;result file&gt;</c>. Results are appended to the
/// file (a WinExe has no console). Run it with the PC left alone and the screen awake.
/// In-app numbers are noisy; only the outside FrameProbe run counts for acceptance.
/// </remarks>
internal static class Program
{
    private const double PhaseSeconds = 5;
    private const double FlingPixelsPerSecond = 3000;

    private static string resultFile = "";
    private static readonly List<string> Lines = [];

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length != 2)
        {
            Console.Error.WriteLine("usage: Kitara.TrackListBench <library folder> <result file>");
            return 2;
        }

        Environment.SetEnvironmentVariable(App.App.LibraryFolderVariableName, Path.GetFullPath(args[0]));
        resultFile = Path.GetFullPath(args[1]);
        Report($"# {DateTime.Now:yyyy-MM-dd HH:mm:ss} {Path.GetFullPath(args[0])}, {Environment.ProcessorCount} logical processors, affinity 0x{Affinity():X}");
        return AppBuilder.Configure<App.App>()
            .UsePlatformDetect()
            .AfterSetup(builder =>
            {
                Dispatcher.UIThread.Post(() => _ = RunAsync(), DispatcherPriority.Background); // RunAsync reports its own failures
            })
            .StartWithClassicDesktopLifetime(args);
    }

    private static long Affinity() =>
        OperatingSystem.IsWindows() || OperatingSystem.IsLinux() ? (long)Process.GetCurrentProcess().ProcessorAffinity : -1;

    private static async Task RunAsync()
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;
        try
        {
            var window = desktop.MainWindow!;
            var list = await WaitForAsync(() => window.GetVisualDescendants().OfType<TrackListView>().FirstOrDefault(), TimeSpan.FromSeconds(30));
            await WaitForAsync(() => list.Rows is { Count: > 0 } ? list : null, TimeSpan.FromSeconds(60));
            await NextFrameAsync(window);
            await NextFrameAsync(window); // the frame that drew the rows has been presented
            var start = DateTime.Now - Process.GetCurrentProcess().StartTime;
            Report($"start to a filled list: {start.TotalMilliseconds:0} ms ({list.Rows!.Count:N0} tracks)");

            await Task.Delay(2000); // let the start-up work and its garbage settle
            var bar = window.GetVisualDescendants().OfType<ScrollBar>().Single(b => b.Name == "TrackListScrollBar");
            var random = new Random(1);
            var page = Math.Max(list.RowHeight, bar.ViewportSize - list.RowHeight);
            var warmUp = new Random(2); // its own sequence, so the jump phase jumps to the same rows as before
            await PhaseAsync(window, list, "warm-up (random jumps)", (bar, _) => bar.Value = warmUp.NextDouble() * bar.Maximum);
            bar.Value = 0;
            await PhaseAsync(window, list, "fling", (bar, elapsed) => Wrap(bar, bar.Value + (FlingPixelsPerSecond * elapsed)));
            await PhaseAsync(window, list, "jump", (bar, _) => bar.Value = random.NextDouble() * bar.Maximum);
            bar.Value = 0;
            await PhaseAsync(window, list, "page down", (bar, _) => Wrap(bar, bar.Value + page));
        }
        catch (Exception ex)
        {
            Report($"failed: {ex}");
        }
        finally
        {
            File.AppendAllLines(resultFile, Lines);
            desktop.Shutdown();
        }

        static void Wrap(ScrollBar bar, double value) => bar.Value = value > bar.Maximum ? 0 : value;
    }

    /// <summary>Scrolls once per frame for <see cref="PhaseSeconds"/> and reports what it cost.</summary>
    private static async Task PhaseAsync(TopLevel window, TrackListView list, string name, Action<ScrollBar, double> step)
    {
        var bar = window.GetVisualDescendants().OfType<ScrollBar>().Single(b => b.Name == "TrackListScrollBar");
        await NextFrameAsync(window);
        var intervals = new List<double>();
        var allocated = GC.GetTotalAllocatedBytes(precise: false);
        var collections = (GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));
        var rows = list.RowsDrawn;
        var words = GlyphTable.WordShapings;
        var cpu = Process.GetCurrentProcess().TotalProcessorTime;
        var clock = Stopwatch.StartNew();
        var last = clock.Elapsed.TotalSeconds;
        while (clock.Elapsed.TotalSeconds < PhaseSeconds)
        {
            await NextFrameAsync(window);
            var now = clock.Elapsed.TotalSeconds;
            intervals.Add((now - last) * 1000);
            step(bar, now - last);
            last = now;
        }

        var seconds = clock.Elapsed.TotalSeconds;
        var megabytes = (GC.GetTotalAllocatedBytes(precise: false) - allocated) / 1048576.0;
        var cpuSeconds = (Process.GetCurrentProcess().TotalProcessorTime - cpu).TotalSeconds;
        intervals.Sort();
        Report(string.Create(
            CultureInfo.InvariantCulture,
            $"{name}: {intervals.Count / seconds:0.0} frames/s, frame interval p50 {Percentile(intervals, 0.5):0.0} ms p95 {Percentile(intervals, 0.95):0.0} ms max {intervals[^1]:0.0} ms; " +
            $"allocation {megabytes / seconds:0.0} MB/s; GCs gen0 {GC.CollectionCount(0) - collections.Item1} gen1 {GC.CollectionCount(1) - collections.Item2} gen2 {GC.CollectionCount(2) - collections.Item3}; " +
            $"rows drawn {(list.RowsDrawn - rows) / (double)intervals.Count:0.0}/frame; word shapings {GlyphTable.WordShapings - words}; CPU {cpuSeconds / seconds * 100:0}% of one core"));
    }

    private static double Percentile(List<double> sorted, double fraction) =>
        sorted.Count == 0 ? 0 : sorted[Math.Min(sorted.Count - 1, (int)(fraction * sorted.Count))];

    private static Task NextFrameAsync(TopLevel window)
    {
        var done = new TaskCompletionSource();
        window.RequestAnimationFrame(_ => done.TrySetResult());
        return done.Task;
    }

    private static async Task<T> WaitForAsync<T>(Func<T?> probe, TimeSpan timeout)
        where T : class
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            if (probe() is { } found) return found;
            if (clock.Elapsed > timeout) throw new TimeoutException("Kitara did not show the track list in time.");
            await Task.Delay(5);
        }
    }

    private static void Report(string line) => Lines.Add(line);
}
