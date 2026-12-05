// PROTOTYPE: track-list control. Throwaway, never merged.
using Avalonia;

namespace KitaraProto;

public sealed class Options
{
    public int Tracks = 100_000;
    public bool Dark;
    public bool Baseline;          // the old ListBox + VirtualizingStackPanel list, for comparison
    public string? Bench;          // run the scripted benchmark, write results to this folder, exit
    public double BenchSeconds = 10;
    public bool A11y;
    public Win32RenderingMode[]? Render;    // --render angle|sw|wgl|vulkan
    public Win32CompositionMode[]? Comp;    // --comp winui|dcomp|lowlat|redir
    public bool UiThreadRender;             // --uithread              // bench with the list focused, so the accessibility proxies are active
}

static class Program
{
    public static Options Opts { get; } = new();

    [STAThread]
    public static void Main(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--tracks": Opts.Tracks = int.Parse(args[++i].Replace("k", "000")); break;
                case "--theme": Opts.Dark = args[++i] == "dark"; break;
                case "--baseline": Opts.Baseline = true; break;
                case "--bench": Opts.Bench = Path.GetFullPath(args[++i]); break;
                case "--a11y": Opts.A11y = true; break;
                case "--seconds": Opts.BenchSeconds = double.Parse(args[++i]); break;
                case "--render": Opts.Render = [args[++i] switch { "sw" => Win32RenderingMode.Software, "wgl" => Win32RenderingMode.Wgl, "vulkan" => Win32RenderingMode.Vulkan, _ => Win32RenderingMode.AngleEgl }]; break;
                case "--comp": Opts.Comp = [args[++i] switch { "dcomp" => Win32CompositionMode.DirectComposition, "lowlat" => Win32CompositionMode.LowLatencyDxgiSwapChain, "redir" => Win32CompositionMode.RedirectionSurface, _ => Win32CompositionMode.WinUIComposition }]; break;
                case "--uithread": Opts.UiThreadRender = true; break;
                case "--affinity": System.Diagnostics.Process.GetCurrentProcess().ProcessorAffinity = (nint)Convert.ToInt64(args[++i], 16); break;
            }
        }
        // --spin: a lowest-priority thread that never sleeps, as JIT tiering's background compiler did during the bench.
        // Tests whether AOT's in-app shortfall on E-cores is wake-up latency of an otherwise idle process.
        if (args.Contains("--spin")) new Thread(() => { while (true) Thread.SpinWait(1000); }) { IsBackground = true, Priority = ThreadPriority.Lowest }.Start();
        Profiler.Start();
        Wake.Start();
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace().With(Win32Opts());

    static Win32PlatformOptions Win32Opts()
    {
        var o = new Win32PlatformOptions { ShouldRenderOnUIThread = Opts.UiThreadRender };
        if (Opts.Render is { } r) o.RenderingMode = r;
        if (Opts.Comp is { } c) o.CompositionMode = c;
        return o;
    }
}
