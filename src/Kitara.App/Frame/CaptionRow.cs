using Avalonia.Controls;
using Avalonia.Input;

namespace Kitara.App.Frame;

/// <summary>
/// Kitara's caption row: the dark bar at the top of the window holding the main menu button at its
/// left. On Windows it sits under Avalonia's drawn minimise, maximise and close buttons; on Linux
/// it sits under the window manager's title bar; macOS has none (its menu is the global menu bar).
/// Dragging its empty part moves the window; double-clicking it maximises or restores.
/// </summary>
public sealed class CaptionRow : Border
{
    public CaptionRow(Control menuButton)
    {
        Name = "CaptionRow";
        Child = new DockPanel { LastChildFill = false, Children = { menuButton } };
        Bind(BackgroundProperty, this.GetResourceObservable("K.Caption"));
        Bind(HeightProperty, this.GetResourceObservable(FrameMetrics.CaptionHeightKey));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.Handled) return; // the menu button's press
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
