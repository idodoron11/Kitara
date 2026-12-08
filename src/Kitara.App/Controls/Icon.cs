using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Kitara.App.Controls;

/// <summary>
/// A single-colour icon: geometry drawn on a square design grid (20 units, Fluent UI System Icons'
/// 20 px set) and scaled to the control's size, filled with <see cref="Foreground"/> (a theme token).
/// Unlike a stretched path, it keeps the icon's position within its grid.
/// </summary>
public sealed class Icon : Control
{
    public const double DesignSize = 20;

    public static readonly StyledProperty<Geometry?> DataProperty =
        AvaloniaProperty.Register<Icon, Geometry?>(nameof(Data));

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        AvaloniaProperty.Register<Icon, IBrush?>(nameof(Foreground));

    static Icon() => AffectsRender<Icon>(DataProperty, ForegroundProperty);

    public Geometry? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        if (Data is null || Foreground is null) return;
        var size = Math.Min(Bounds.Width, Bounds.Height);
        if (size <= 0) return;
        var scale = size / DesignSize;
        var offset = new Vector((Bounds.Width - size) / 2, (Bounds.Height - size) / 2);
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(offset)))
        {
            context.DrawGeometry(Foreground, null, Data);
        }
    }
}
