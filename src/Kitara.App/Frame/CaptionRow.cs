using Avalonia.Controls;
using Avalonia.Input;

namespace Kitara.App.Frame;

/// <summary>
/// Kitara's caption row on Windows: the empty dark bar under Avalonia's drawn minimise, maximise
/// and close buttons. Dragging it moves the window; double-clicking it maximises or restores. A
/// separate piece, so each OS can drop it (macOS and Linux keep their native decorations) or a
/// later milestone can fill it (tabs, the main menu button).
/// </summary>
public sealed class CaptionRow : Border
{
    public CaptionRow()
    {
        Name = "CaptionRow";
        Bind(BackgroundProperty, this.GetResourceObservable("K.Caption"));
        Bind(HeightProperty, this.GetResourceObservable(FrameMetrics.CaptionHeightKey));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (TopLevel.GetTopLevel(this) is not Window window) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        e.Handled = true;
        if (e.ClickCount == 2)
        {
            window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }
        else
        {
            window.BeginMoveDrag(e);
        }
    }
}
