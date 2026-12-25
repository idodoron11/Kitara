using Avalonia.Platform.Storage;
using Kitara.App.Commands;
using Kitara.App.Features.Messages;
using Kitara.App.Localisation;
using Kitara.Settings;

namespace Kitara.App;

// View ▸ Import/Export's settings snapshots: save the Preferences to a file, load one, undo the load.
public sealed partial class MainWindow
{
    /// <summary>
    /// Shows the OS save dialog with the given options and returns the chosen file's local path, or
    /// null. Defaults to Avalonia's storage provider; tests stand in for the OS dialog here.
    /// </summary>
    public Func<FilePickerSaveOptions, Task<string?>> ShowSaveFileDialog { get; init; }

    private FilePickerFileType SnapshotFileType => new(Strings.SettingsSnapshotFilter) { Patterns = ["*.json"] };

    /// <summary>The save dialog's options for a settings snapshot: a JSON file, "Kitara settings" by default.</summary>
    public FilePickerSaveOptions SaveSnapshotDialogOptions() => new()
    {
        Title = Strings.SaveSettingsSnapshotDialogTitle,
        SuggestedFileName = Strings.SettingsSnapshotSuggestedName,
        DefaultExtension = "json",
        FileTypeChoices = [SnapshotFileType],
        ShowOverwritePrompt = true,
    };

    /// <summary>The open dialog's options for a settings snapshot: JSON files by default, "All files" offered.</summary>
    public FilePickerOpenOptions LoadSnapshotDialogOptions() => new()
    {
        Title = Strings.LoadSettingsSnapshotDialogTitle,
        AllowMultiple = false,
        FileTypeFilter = [SnapshotFileType, new FilePickerFileType(Strings.AllFilesFilter) { Patterns = ["*.*"] }],
    };

    /// <summary>The snapshot items of the main menu, once the window has settings.</summary>
    private void RegisterSnapshotActions()
    {
        _menuActions[MainMenu.SaveSettingsSnapshot] = SaveSettingsSnapshotAsync;
        _menuActions[MainMenu.LoadSettingsSnapshot] = LoadSettingsSnapshotAsync;
        _menuActions[MainMenu.UndoSettingsLoad] = UndoSettingsLoadAsync;
    }

    /// <summary>
    /// Whether a menu-only action shows: it has a handler, and Undo Settings Load only while there
    /// is a load to undo, so that no item does nothing.
    /// </summary>
    private bool IsActionShown(string action) =>
        _menuActions.ContainsKey(action) && (action != MainMenu.UndoSettingsLoad || _settings?.CanUndoSnapshotLoad == true);

    /// <summary>Asks where to save, then writes the <b>Preferences</b> there (never the <b>UI state</b>).</summary>
    public async Task SaveSettingsSnapshotAsync()
    {
        if (_settings is not { } settings || await ShowSaveFileDialog(SaveSnapshotDialogOptions()) is not { } path) return;
        try
        {
            settings.SaveSnapshot(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await MessageDialog.ShowAsync(this, Message.Format(Strings.SettingsSnapshotNotSaved, ("file", Path.GetFileName(path)), ("reason", ex.Message)));
        }
    }

    /// <summary>
    /// Asks for a snapshot and loads it, applying it as the Preferences dialog's Apply does: a change
    /// that needs a restart offers one.
    /// </summary>
    public async Task LoadSettingsSnapshotAsync()
    {
        if (_settings is not { } settings || await ShowOpenFileDialog(LoadSnapshotDialogOptions()) is not { } path) return;
        SettingsChange change;
        try
        {
            change = settings.LoadSnapshot(path);
        }
        catch (InvalidDataException)
        {
            await MessageDialog.ShowAsync(this, Message.Format(Strings.SettingsSnapshotUnreadable, ("file", Path.GetFileName(path))));
            return;
        }

        await OfferRestartAsync(settings, change);
    }

    /// <summary>Brings back the <b>Preferences</b> the last load replaced, applied as a load is.</summary>
    public async Task UndoSettingsLoadAsync()
    {
        if (_settings is not { CanUndoSnapshotLoad: true } settings) return;
        SettingsChange change;
        try
        {
            change = settings.UndoSnapshotLoad();
        }
        catch (InvalidDataException)
        {
            await MessageDialog.ShowAsync(this, Strings.SettingsSnapshotUndoUnreadable);
            return;
        }

        await OfferRestartAsync(settings, change);
    }

    /// <summary>When the change needs a restart, asks to restart now; Yes saves the settings and restarts Kitara.</summary>
    private async Task OfferRestartAsync(ISettingsStore settings, SettingsChange change)
    {
        ShowMacMenu(); // Undo Settings Load may have come or gone
        if (!change.RequiresRestart) return;
        if (await MessageDialog.AskYesNoAsync(this, Strings.SettingsSnapshotRestartQuestion) != MessageAnswer.Yes) return;
        settings.Save();
        ApplicationExit.Restart();
    }

    private async Task<string?> ShowStorageProviderSaveDialogAsync(FilePickerSaveOptions options)
    {
        var file = await StorageProvider.SaveFilePickerAsync(options);
        return file?.TryGetLocalPath();
    }
}
