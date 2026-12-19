using Avalonia.Input;
using Avalonia.Platform.Storage;
using Kitara.App.Localisation;
using Kitara.Audio;
using Kitara.Library;

namespace Kitara.App;

// Adding and opening files: the OS pickers and drops on the window.
public sealed partial class MainWindow
{
    /// <summary>
    /// Shows the OS file dialog with the given options and returns the picked file's local path, or
    /// null. Defaults to Avalonia's storage provider; tests stand in for the OS dialog here.
    /// </summary>
    public Func<FilePickerOpenOptions, Task<string?>> ShowOpenFileDialog { get; init; }

    /// <summary>The open-file dialog's options: supported audio files by default, "All files" offered.</summary>
    public static FilePickerOpenOptions OpenFileDialogOptions() => new()
    {
        Title = Strings.OpenStreamDialogTitle,
        AllowMultiple = false,
        FileTypeFilter =
        [
            new FilePickerFileType(Strings.AudioFilesFilter)
            {
                Patterns = [.. SupportedFiles.Extensions.Select(extension => "*" + extension)],
            },
            new FilePickerFileType(Strings.AllFilesFilter) { Patterns = ["*.*"] },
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

    /// <summary>The scan picker's options: one folder.</summary>
    public static FolderPickerOpenOptions ScanFolderDialogOptions() => new()
    {
        Title = Strings.ScanFolderDialogTitle,
        AllowMultiple = false,
    };

    /// <summary>
    /// The add-files picker's options: several files, filtered to the extensions a <b>Scan</b> takes
    /// (no "All files": other files would not be added).
    /// </summary>
    public static FilePickerOpenOptions AddFilesDialogOptions() => new()
    {
        Title = Strings.AddFilesDialogTitle,
        AllowMultiple = true,
        FileTypeFilter =
        [
            new FilePickerFileType(Strings.AudioFilesFilter)
            {
                Patterns = [.. ScannedFiles.Extensions.Order(StringComparer.Ordinal).Select(extension => "*" + extension)],
            },
        ],
    };

    /// <summary>Asks the OS folder picker for a folder and adds it to the Library (a <b>Scan</b>).</summary>
    public async Task ScanFolderAsync()
    {
        var path = await ShowFolderDialog(ScanFolderDialogOptions());
        if (path is not null) await AddAsync([path]);
    }

    /// <summary>Asks the OS file picker for files and adds them to the Library under the Scan's rules.</summary>
    public async Task AddFilesAsync()
    {
        var paths = await ShowAddFilesDialog(AddFilesDialogOptions());
        if (paths.Count > 0) await AddAsync(paths);
    }

    /// <summary>Asks the OS file dialog for one file and hands its path to the view model.</summary>
    public async Task OpenFileAsync()
    {
        var path = await ShowOpenFileDialog(OpenFileDialogOptions());
        if (path is not null) await OpenAsync(path);
    }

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
