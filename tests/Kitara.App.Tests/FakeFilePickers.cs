using Avalonia.Platform.Storage;

namespace Kitara.App.Tests;

/// <summary>Stands in for the OS file and folder pickers: keeps what each was asked for and gives the test's pick.</summary>
public sealed class FakeFilePickers
{
    public List<FilePickerOpenOptions> OpenFileDialogs { get; } = [];

    /// <summary>The file picked to open; null cancels the picker.</summary>
    public string? FileToOpen { get; set; }

    public List<FolderPickerOpenOptions> FolderDialogs { get; } = [];

    /// <summary>The folder picked; null cancels the picker.</summary>
    public string? Folder { get; set; }

    public List<FilePickerOpenOptions> AddFilesDialogs { get; } = [];

    /// <summary>The files picked to add; none cancels the picker.</summary>
    public IReadOnlyList<string> FilesToAdd { get; set; } = [];

    public Task<string?> OpenFileAsync(FilePickerOpenOptions options)
    {
        OpenFileDialogs.Add(options);
        return Task.FromResult(FileToOpen);
    }

    public Task<string?> PickFolderAsync(FolderPickerOpenOptions options)
    {
        FolderDialogs.Add(options);
        return Task.FromResult(Folder);
    }

    public Task<IReadOnlyList<string>> AddFilesAsync(FilePickerOpenOptions options)
    {
        AddFilesDialogs.Add(options);
        return Task.FromResult(FilesToAdd);
    }
}
