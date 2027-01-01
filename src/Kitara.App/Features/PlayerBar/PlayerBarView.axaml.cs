using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace Kitara.App.Features.PlayerBar;

public sealed partial class PlayerBarView : UserControl
{
    private double _wheelTurned; // since the last volume step; a touchpad turns in fractions of one

    public PlayerBarView() => InitializeComponent();

    /// <summary>Opens the volume button's pop-up.</summary>
    public void ShowVolume() => VolumeButton.Flyout!.ShowAt(VolumeButton);

    // The arrow keys then move the slider. Posted, because once opened the flyout focuses its first button.
    private void OnVolumeOpened(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() => VolumeSlider.Focus());

    private void OnVolumeWheel(object? sender, PointerWheelEventArgs e)
    {
        e.Handled = true;
        if (DataContext is not PlayerBarViewModel { Volume: { } volume }) return;
        if (e.Delta.Y * _wheelTurned < 0) _wheelTurned = 0; // it turned back
        _wheelTurned += e.Delta.Y;
        for (; _wheelTurned >= 1; _wheelTurned--) volume.Up();
        for (; _wheelTurned <= -1; _wheelTurned++) volume.Down();
    }
}
