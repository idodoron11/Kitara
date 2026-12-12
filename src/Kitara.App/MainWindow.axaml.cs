using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Kitara.App.Controls.TrackList;
using Kitara.App.Frame;
using Kitara.Audio;
using Kitara.Library;
using Kitara.Platform;

namespace Kitara.App;

public sealed partial class MainWindow : Window
{
    private HostOs _hostOs;
    private CaptionRow? _captionRow;

    public MainWindow()
    {
        InitializeComponent();
        ApplyMetrics();
        HostOs = Host.Os;
        // Tunnel, so Space toggles even when a button has focus (a focused button would click).
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        ShowOpenFileDialog = ShowStorageProviderDialogAsync;
        ShowFolderDialog = ShowStorageProviderFolderDialogAsync;
        ShowAddFilesDialog = ShowStorageProviderFilesDialogAsync;
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        ContentArea.AddHandler(DragDrop.DropEvent, OnTrackListDrop);
    }

    private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

    /// <summary>What the track list pokes while it scrolls (the composition root gives Platform's); does nothing by default.</summary>
    public IScrollWake ScrollWake
    {
        get => TrackList.Wake;
        init => TrackList.Wake = value;
    }

    /// <summary>
    /// The OS whose window frame is drawn (defaults to the running OS; tests pick one). Windows:
    /// the client area is extended, Avalonia draws only minimise, maximise and close, and Kitara
    /// draws its caption row. macOS: the native caption bar with traffic lights (dark, because the
    /// window is Dark); the bundle supplies the name in the menu bar. Linux: the window manager's
    /// decorations.
    /// </summary>
    public HostOs HostOs
    {
        get => _hostOs;
        init => ApplyChrome(value);
    }

    private void ApplyChrome(HostOs os)
    {
        _hostOs = os;
        var drawsCaptionRow = os == HostOs.Windows;
        ExtendClientAreaToDecorationsHint = drawsCaptionRow;
        if (drawsCaptionRow && _captionRow is null)
        {
            _captionRow = new CaptionRow();
            DockPanel.SetDock(_captionRow, Dock.Top);
            Frame.Children.Insert(0, _captionRow);
        }
        else if (!drawsCaptionRow && _captionRow is not null)
        {
            Frame.Children.Remove(_captionRow);
            _captionRow = null;
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == FontSizeProperty || change.Property == FontFamilyProperty) ApplyMetrics();
    }

    /// <summary>Sizes follow the UI font, so each OS's font and a larger font size fit.</summary>
    private void ApplyMetrics()
    {
        var metrics = FrameMetrics.Measure(FontFamily, FontSize);
        metrics.ApplyTo(Resources);
        ExtendClientAreaTitleBarHeightHint = metrics.CaptionHeight;
    }

    /// <summary>
    /// Space toggles play/pause unless focus is in a text field. An interim binding: milestone 03's
    /// command catalogue and configurable hotkeys replace it.
    /// </summary>
    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || e.KeyModifiers != KeyModifiers.None) return;
        if (FocusManager?.GetFocusedElement() is TextBox) return;
        if (ViewModel?.PlayerBar.PlayPauseCommand is { } command && command.CanExecute(null)) command.Execute(null);
        e.Handled = true;
    }

    /// <summary>
    /// Shows the OS file dialog with the given options and returns the picked file's local path, or
    /// null. Defaults to Avalonia's storage provider; tests stand in for the OS dialog here.
    /// </summary>
    public Func<FilePickerOpenOptions, Task<string?>> ShowOpenFileDialog { get; init; }

    /// <summary>The open-file dialog's options: supported audio files by default, "All files" offered.</summary>
    public static FilePickerOpenOptions OpenFileDialogOptions() => new()
    {
        Title = "Open file",
        AllowMultiple = false,
        FileTypeFilter =
        [
            new FilePickerFileType("Audio files")
            {
                Patterns = [.. SupportedFiles.Extensions.Select(extension => "*" + extension)],
            },
            new FilePickerFileType("All files") { Patterns = ["*.*"] },
        ],
    };

    /// <summary>
    /// Shows the OS folder picker with the given options and returns the picked folder's local path,
    /// or null. Defaults to Avalonia's storage provider; tests stand in for the OS picker here.
    /// </summary>
    public Func<FolderPickerOpenOptions, Task<string?>> ShowFolderDialog { get; init; }

    /// <summary>
    /// Shows the OS file picker with the given options and returns the picked files' local paths
    /// (none if cancelled). Defaults to Avalonia's storage provider; tests stand in for the OS picker here.
    /// </summary>
    public Func<FilePickerOpenOptions, Task<IReadOnlyList<string>>> ShowAddFilesDialog { get; init; }

    /// <summary>The add-folder picker's options: one folder.</summary>
    public static FolderPickerOpenOptions AddFolderDialogOptions() => new()
    {
        Title = "Add folder",
        AllowMultiple = false,
    };

    /// <summary>
    /// The add-files picker's options: several files, filtered to the extensions a <b>Scan</b> takes
    /// (no "All files": other files would not be added).
    /// </summary>
    public static FilePickerOpenOptions AddFilesDialogOptions() => new()
    {
        Title = "Add files",
        AllowMultiple = true,
        FileTypeFilter =
        [
            new FilePickerFileType("Audio files")
            {
                Patterns = [.. ScannedFiles.Extensions.Order(StringComparer.Ordinal).Select(extension => "*" + extension)],
            },
        ],
    };

    /// <summary>
    /// Ctrl+O (Cmd+O on macOS) opens a file without adding it; Ctrl+Shift+O (Cmd+Shift+O) adds a
    /// folder. Interim bindings: milestone 03's command catalogue and menus replace them.
    /// </summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.O) return;
        var command = Host.Os == HostOs.MacOS ? KeyModifiers.Meta : KeyModifiers.Control;
        if (e.KeyModifiers == command)
        {
            e.Handled = true;
            _ = OpenFileAsync();
        }
        else if (e.KeyModifiers == (command | KeyModifiers.Shift))
        {
            e.Handled = true;
            _ = AddFolderAsync();
        }
    }

    /// <summary>Asks the OS folder picker for a folder and adds it to the Library (a <b>Scan</b>).</summary>
    public async Task AddFolderAsync()
    {
        var path = await ShowFolderDialog(AddFolderDialogOptions());
        if (path is not null) await AddAsync([path]);
    }

    /// <summary>Asks the OS file picker for files and adds them to the Library under the Scan's rules.</summary>
    public async Task AddFilesAsync()
    {
        var paths = await ShowAddFilesDialog(AddFilesDialogOptions());
        if (paths.Count > 0) await AddAsync(paths);
    }

    /// <summary>Interim: milestone 03's Add folder command replaces this link.</summary>
    private void OnAddFolderLinkClick(object? sender, RoutedEventArgs e) => _ = AddFolderAsync();

    /// <summary>Interim: milestone 03's Add files command replaces this link.</summary>
    private void OnAddFilesLinkClick(object? sender, RoutedEventArgs e) => _ = AddFilesAsync();

    /// <summary>Asks the OS file dialog for one file and hands its path to the view model.</summary>
    public async Task OpenFileAsync()
    {
        var path = await ShowOpenFileDialog(OpenFileDialogOptions());
        if (path is not null) await OpenAsync(path);
    }

    private void OnOpenFileLinkClick(object? sender, RoutedEventArgs e) => _ = OpenFileAsync();

    private async Task<string?> ShowStorageProviderDialogAsync(FilePickerOpenOptions options)
    {
        var files = await StorageProvider.OpenFilePickerAsync(options);
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    private async Task<string?> ShowStorageProviderFolderDialogAsync(FolderPickerOpenOptions options)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(options);
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    private async Task<IReadOnlyList<string>> ShowStorageProviderFilesDialogAsync(FilePickerOpenOptions options)
    {
        var files = await StorageProvider.OpenFilePickerAsync(options);
        return [.. files.Select(file => file.TryGetLocalPath()).OfType<string>()];
    }

    private static void OnDragOver(object? sender, DragEventArgs e) =>
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;

    /// <summary>
    /// A drop on the track list (the content area) adds the dropped folders and files to the
    /// Library: folders are scanned, files follow the same rules. It is handled here, so the
    /// window's play-on-drop does not also run.
    /// </summary>
    private void OnTrackListDrop(object? sender, DragEventArgs e)
    {
        var paths = (e.DataTransfer.TryGetFiles() ?? [])
            .Select(item => item.TryGetLocalPath())
            .OfType<string>()
            .ToArray();
        if (paths.Length == 0 || ViewModel is null) return;
        e.Handled = true;
        _ = AddAsync(paths);
    }

    /// <summary>A drop outside the track list opens the first file with a supported extension; folders and other files are ignored.</summary>
    private void OnDrop(object? sender, DragEventArgs e)
    {
        var path = (e.DataTransfer.TryGetFiles() ?? [])
            .OfType<IStorageFile>()
            .Select(file => file.TryGetLocalPath())
            .FirstOrDefault(local => local is not null && SupportedFiles.IsSupported(local));
        if (path is null) return;
        e.Handled = true;
        _ = OpenAsync(path);
    }

    private Task AddAsync(IReadOnlyList<string> paths) =>
        ViewModel is { } viewModel ? viewModel.TrackList.AddCommand.ExecuteAsync(paths) : Task.CompletedTask;

    private Task OpenAsync(string path) =>
        ViewModel is { } viewModel ? viewModel.OpenCommand.ExecuteAsync(path) : Task.CompletedTask;
}
