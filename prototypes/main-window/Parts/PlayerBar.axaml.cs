using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
namespace KitaraProto;
public partial class PlayerBar : UserControl
{
    public PlayerBar() => InitializeComponent();
    /// <summary>The config-driven shell places the status bar and the main player as separate panels.</summary>
    public static PlayerBar StatusOnly() { var p = new PlayerBar(); p.Player.IsVisible = false; return p; }
    public static PlayerBar PlayerOnly() { var p = new PlayerBar(); p.Status.IsVisible = false; return p; }
}

/// <summary>Fake spectrum: random bars, redrawn ~12 times a second.</summary>
public sealed class Spectrum : Control
{
    readonly Random _r = new();
    public Spectrum() => DispatcherTimer.Run(() => { InvalidateVisual(); return true; }, TimeSpan.FromMilliseconds(80));
    public override void Render(DrawingContext ctx)
    {
        var fg = (this.FindResource("K.PlayerFg") as IBrush) ?? Brushes.Gray;
        var dim = (this.FindResource("K.PlayerFg2") as IBrush) ?? Brushes.DimGray;
        int bars = 9; double w = Bounds.Width / bars;
        for (int i = 0; i < bars; i++)
        {
            int lit = _r.Next(2, 8);
            for (int s = 0; s < 8; s++)
                ctx.FillRectangle(s < lit ? fg : dim, new Rect(i * w, Bounds.Height - (s + 1) * (Bounds.Height / 8), w - 1, Bounds.Height / 8 - 1));
        }
    }
}
