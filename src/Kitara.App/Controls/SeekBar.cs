using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Kitara.App.Controls;

/// <summary>
/// A slim, custom-drawn progress bar that seeks: it draws a thin track filled to <see cref="Value"/>,
/// and a click or a drag runs <see cref="Command"/> with the fraction (0 to 1) where the pointer is
/// released. While dragging, the fill follows the pointer; nothing seeks until the release.
/// The whole control height is hit-testable, so the bar is easy to grab although it draws thin.
/// </summary>
public sealed class SeekBar : Control
{
    public static readonly StyledProperty<double> ValueProperty =
        AvaloniaProperty.Register<SeekBar, double>(nameof(Value));

    public static readonly StyledProperty<IBrush?> TrackBrushProperty =
        AvaloniaProperty.Register<SeekBar, IBrush?>(nameof(TrackBrush));

    public static readonly StyledProperty<IBrush?> FillBrushProperty =
        AvaloniaProperty.Register<SeekBar, IBrush?>(nameof(FillBrush));

    public static readonly StyledProperty<double> TrackThicknessProperty =
        AvaloniaProperty.Register<SeekBar, double>(nameof(TrackThickness), 2);

    public static readonly StyledProperty<ICommand?> CommandProperty =
        AvaloniaProperty.Register<SeekBar, ICommand?>(nameof(Command));

    private double? _dragFraction;

    static SeekBar()
    {
        AffectsRender<SeekBar>(ValueProperty, TrackBrushProperty, FillBrushProperty, TrackThicknessProperty);
        AffectsMeasure<SeekBar>(TrackThicknessProperty);
        FocusableProperty.OverrideDefaultValue<SeekBar>(false);
    }

    /// <summary>The fraction played, 0 to 1.</summary>
    public double Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public IBrush? TrackBrush
    {
        get => GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    public IBrush? FillBrush
    {
        get => GetValue(FillBrushProperty);
        set => SetValue(FillBrushProperty, value);
    }

    /// <summary>The drawn height of the track, centred in the control.</summary>
    public double TrackThickness
    {
        get => GetValue(TrackThicknessProperty);
        set => SetValue(TrackThicknessProperty, value);
    }

    /// <summary>Run with the released fraction (a <see cref="double"/>, 0 to 1).</summary>
    public ICommand? Command
    {
        get => GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) => new(0, TrackThickness);

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(Brushes.Transparent, bounds); // hit-testable everywhere
        var thickness = Math.Min(TrackThickness, bounds.Height);
        var top = Math.Round((bounds.Height - thickness) / 2);
        var track = new Rect(0, top, bounds.Width, thickness);
        if (TrackBrush is { } trackBrush) context.FillRectangle(trackBrush, track);
        var fraction = Math.Clamp(_dragFraction ?? Value, 0, 1);
        if (FillBrush is { } fillBrush && fraction > 0)
            context.FillRectangle(fillBrush, track.WithWidth(Math.Round(bounds.Width * fraction)));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        e.Pointer.Capture(this);
        Drag(e);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragFraction is not null && e.Pointer.Captured == this) Drag(e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragFraction is null) return;
        var fraction = FractionAt(e);
        e.Pointer.Capture(null);
        _dragFraction = null;
        InvalidateVisual();
        e.Handled = true;
        if (Command is { } command && command.CanExecute(fraction)) command.Execute(fraction);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_dragFraction is null) return;
        _dragFraction = null; // cancelled: nothing seeks
        InvalidateVisual();
    }

    private void Drag(PointerEventArgs e)
    {
        _dragFraction = FractionAt(e);
        InvalidateVisual();
    }

    private double FractionAt(PointerEventArgs e) =>
        Bounds.Width <= 0 ? 0 : Math.Clamp(e.GetPosition(this).X / Bounds.Width, 0, 1);
}
