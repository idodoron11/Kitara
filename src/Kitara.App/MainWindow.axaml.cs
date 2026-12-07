using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;

namespace Kitara.App;

public sealed partial class MainWindow : Window
{
    public MainWindow() => InitializeComponent();

    private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

    /// <summary>
    /// Ctrl+O (Cmd+O on macOS) opens a file. An interim binding: milestone 03's command catalogue
    /// and menus replace it.
    /// </summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.O) return;
        var command = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (e.KeyModifiers != command) return;
        e.Handled = true;
        _ = OpenFileAsync();
    }

    /// <summary>Asks the OS file dialog for one file and hands its path to the view model.</summary>
    public async Task OpenFileAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open file",
            AllowMultiple = false,
        });
        var path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
        if (path is not null && ViewModel is { } viewModel) await viewModel.OpenCommand.ExecuteAsync(path);
    }
}
