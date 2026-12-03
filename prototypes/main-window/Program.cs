// PROTOTYPE: throwaway. Answers musicbee-clone ticket "Main window layout". Never merged.
using Avalonia;

namespace KitaraProto;

public static class Program
{
    public static Options Opts { get; private set; } = new();

    [STAThread]
    public static void Main(string[] args)
    {
        Opts = Options.Parse(args);
        AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace()
            .StartWithClassicDesktopLifetime(args);
    }
}

public sealed class Options
{
    public string Variant = "F";
    public string Theme = "light";
    public int Width = 1280, Height = 800;
    public int Albums = 60;
    public string? View;         // --view albums: open variant D on the "Releases" playlist (Albums view)
    public int OpenAlbum = -1;   // --open N: expand album N in the Albums view
    public string? ShotDir;      // --shot <dir>: render every variant x theme to PNG, then exit
    public string? ExerciseDir;  // --exercise <dir>: scripted live changes on the config shell, snapshots + timings
    public bool InterFont;       // --inter: force the bundled Inter font (snapshot-test font)

    public static Options Parse(string[] a)
    {
        var o = new Options();
        for (int i = 0; i < a.Length; i++)
        {
            string Next() => i + 1 < a.Length ? a[++i] : "";
            switch (a[i])
            {
                case "--variant": o.Variant = Next().ToUpperInvariant(); break;
                case "--theme": o.Theme = Next().ToLowerInvariant(); break;
                case "--size":
                    var p = Next().Split('x');
                    o.Width = int.Parse(p[0]); o.Height = int.Parse(p[1]); break;
                case "--albums": o.Albums = int.Parse(Next()); break;
                case "--shot": o.ShotDir = Next(); break;
                case "--view": o.View = Next(); break;
                case "--open": o.OpenAlbum = int.Parse(Next()); break;
                case "--exercise": o.ExerciseDir = Next(); break;
                case "--inter": o.InterFont = true; break;
            }
        }
        return o;
    }
}
