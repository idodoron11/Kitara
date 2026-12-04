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
    public bool A11y;              // bench with the list focused, so the accessibility proxies are active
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
            }
        }
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
}
