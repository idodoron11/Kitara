using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.Platform;
using Kitara.Playback;
using Kitara.Tags.Tests;

namespace Kitara.App.Tests.Features;

/// <summary>
/// Adding music from the main window, headless, over a real <b>Library</b> in a temporary folder and
/// the real Player over capture output: File ▸ Add Files to Library… and Scan Folders for New
/// Files…, and drops of files. The menu is driven through the menu button, so the window draws the
/// Windows frame. The OS folder and file pickers are the one thing stood in for
/// (<see cref="MainWindow.ShowFolderDialog"/>, <see cref="MainWindow.ShowAddFilesDialog"/>).
/// </summary>
public sealed class AddingMusicTests : MainWindowTestBase
{
    private string Song(string name, string title) =>
        TaggedMedia.Mp3(_music, name, new TestTags(Title: title, Artist: "Artist"));

    private IEnumerable<string> ListedTitles() =>
        Enumerable.Range(0, _viewModel.TrackList.Rows.Count)
            .Select(row => _viewModel.TrackList.Rows.Text(row, TitleColumn));

    private int TitleColumn => _viewModel.TrackList.Columns.Select((c, i) => (c, i)).Single(x => x.c.Header == "Title").i;

    [AvaloniaFact]
    public async Task The_hint_names_the_file_menu_and_shows_only_while_the_library_is_empty()
    {
        var window = ShowWindow(HostOs.Windows);
        var hint = Part<TextBlock>(window, "OpenHint");
        Assert.True(hint.IsEffectivelyVisible);
        Assert.Contains("File menu", hint.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), b => b.Name is "AddFolderLink" or "AddFilesLink" or "OpenFileLink");

        Song("one.mp3", "One");
        await _viewModel.TrackList.AddCommand.ExecuteAsync(new[] { _music });

        UiWaitUntil(() => !hint.IsEffectivelyVisible, "the hint hides once the Library has a Track");
        window.Close();
    }

    [AvaloniaFact]
    public void Scan_folders_for_new_files_scans_the_picked_folder_without_playing()
    {
        Song("a.mp3", "Alpha");
        TaggedMedia.Flac(Directory.CreateDirectory(Path.Combine(_music, "sub")).FullName, "b.flac", new TestTags(Title: "Beta", Artist: "Artist"));
        _pickers.Folder = _music;
        var window = ShowWindow(HostOs.Windows);

        MainMenuDriver.Click(window, "File", "Scan Folders for New Files…");

        UiWaitUntil(() => _viewModel.TrackList.Rows.Count == 2, "the picked folder's tracks are listed");
        Assert.Equal(["Alpha", "Beta"], ListedTitles().Order(StringComparer.Ordinal));
        Assert.Single(_pickers.FolderDialogs);
        Assert.False(_pickers.FolderDialogs[0].AllowMultiple);
        Assert.Equal(PlayerState.NoFile, _player.Current.State);
        window.Close();
    }

    [AvaloniaFact]
    public void A_cancelled_folder_picker_adds_nothing()
    {
        Song("a.mp3", "Alpha");
        var window = ShowWindow(HostOs.Windows);

        MainMenuDriver.Click(window, "File", "Scan Folders for New Files…");
        Dispatcher.UIThread.RunJobs();

        Assert.Single(_pickers.FolderDialogs);
        Assert.True(_viewModel.TrackList.IsEmpty);
        window.Close();
    }

    [AvaloniaFact]
    public void Add_files_to_library_adds_the_picked_files_from_a_multi_select_picker_filtered_to_the_scanned_extensions()
    {
        var one = Song("one.mp3", "One");
        Song("not-picked.mp3", "Not picked");
        var two = TaggedMedia.Flac(_music, "two.flac", new TestTags(Title: "Two", Artist: "Artist"));
        _pickers.FilesToAdd = [one, two];
        var window = ShowWindow(HostOs.Windows);

        MainMenuDriver.Click(window, "File", "Add Files to Library…");

        UiWaitUntil(() => _viewModel.TrackList.Rows.Count == 2, "the picked files are listed");
        Assert.Equal(["One", "Two"], ListedTitles().Order(StringComparer.Ordinal));
        var options = Assert.Single(_pickers.AddFilesDialogs);
        Assert.True(options.AllowMultiple);
        var filter = Assert.Single(options.FileTypeFilter!);
        Assert.Contains("*.mp3", filter.Patterns!);
        Assert.Contains("*.flac", filter.Patterns!);
        Assert.Contains("*.mod", filter.Patterns!);      // scanned though not playable yet
        Assert.DoesNotContain("*.cda", filter.Patterns!); // CD tracks are never scanned
        Assert.DoesNotContain("*.asx", filter.Patterns!); // nor streams
        Assert.DoesNotContain("*.*", filter.Patterns!);
        Assert.Equal(PlayerState.NoFile, _player.Current.State);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Files_dropped_on_the_track_list_are_added_without_playing()
    {
        var one = Song("one.mp3", "One");
        Song("not-dropped.mp3", "Not dropped");
        var two = TaggedMedia.Flac(_music, "two.flac", new TestTags(Title: "Two", Artist: "Artist"));
        var window = ShowWindow(HostOs.Windows);
        var data = new DataTransfer();
        data.Add(DataTransferItem.CreateFile((await window.StorageProvider.TryGetFileFromPathAsync(one))!));
        data.Add(DataTransferItem.CreateFile((await window.StorageProvider.TryGetFileFromPathAsync(two))!));
        var list = Part<Control>(window, "TrackList");
        var point = list.TranslatePoint(new Point(8, 40), window)!.Value;

        window.DragDrop(point, RawDragEventType.DragEnter, data, DragDropEffects.Copy);
        window.DragDrop(point, RawDragEventType.DragOver, data, DragDropEffects.Copy);
        window.DragDrop(point, RawDragEventType.Drop, data, DragDropEffects.Copy);

        UiWaitUntil(() => _viewModel.TrackList.Rows.Count == 2, "the dropped files are listed");
        Assert.Equal(["One", "Two"], ListedTitles().Order(StringComparer.Ordinal));
        Assert.Equal(PlayerState.NoFile, _player.Current.State);
        window.Close();
    }
}
