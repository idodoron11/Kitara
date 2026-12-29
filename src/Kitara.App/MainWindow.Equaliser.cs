using Avalonia.Controls;
using Kitara.App.Features.Equaliser;
using Kitara.App.Frame;

namespace Kitara.App;

// The equaliser window: at most one, which closes with the main window.
public sealed partial class MainWindow
{
    private EqualiserWindow? _equaliser;

    /// <summary>Opens the equaliser window, or brings the open one to the front.</summary>
    private void ShowEqualiser()
    {
        if (ViewModel is not { } viewModel) return;
        if (_equaliser is { } open)
        {
            if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
            open.Activate();
            return;
        }

        var window = new EqualiserWindow { DataContext = viewModel.Equaliser };
        WindowPlacement.Attach(window, _settings, RememberedPlacement.Equaliser, ScreenList);
        window.Closed += (_, _) => _equaliser = null;
        _equaliser = window;
        window.Show(this);
    }
}
