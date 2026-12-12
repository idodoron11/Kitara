using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.Audio.Tests;
using Kitara.Fields;
using Kitara.Library;
using Kitara.Platform;
using Kitara.Playback;
using Kitara.Tags.Tests;

namespace Kitara.App.Tests.Features;

/// <summary>
/// Adding music from the main window, headless, over a real <b>Library</b> in a temporary folder and
/// the real Player over capture output: the empty list's links, the interim add-folder key, drops of
/// files, and opening without adding. The OS folder and file pickers are the one thing stood in for
/// (<see cref="MainWindow.ShowFolderDialog"/>, <see cref="MainWindow.ShowAddFilesDialog"/>,
/// <see cref="MainWindow.ShowOpenFileDialog"/>).
/// </summary>
public sealed class AddingMusicTests : PlaybackTestBase
{
    private readonly MainWindowViewModel _viewModel;
    private readonly string _music;
    private readonly List<FolderPickerOpenOptions> _folderDialogs = [];
    private readonly List<FilePickerOpenOptions> _addFilesDialogs = [];
    private string? _folderPick;
    private IReadOnlyList<string> _filesPick = [];
    private string? _openPick;

    public AddingMusicTests()
    {
        _viewModel = new MainWindowViewModel(_player, _library);
        _music = Directory.CreateDirectory(Path.Combine(_folder, "music")).FullName;
    }

    public override void Dispose()
    {
        _viewModel.Dispose();
        base.Dispose();
    }

    private MainWindow ShowWindow()
    {
        var window = new MainWindow
        {
            DataContext = _viewModel,
            ShowFolderDialog = options =>
            {
                _folderDialogs.Add(options);
                return Task.FromResult(_folderPick);
            },
            ShowAddFilesDialog = options =>
            {
                _addFilesDialogs.Add(options);
                return Task.FromResult(_filesPick);
            },
            ShowOpenFileDialog = _ => Task.FromResult(_openPick),
        };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static T Part<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static void Click(Window window, Control control)
    {
        var centre = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(centre, MouseButton.Left);
        window.MouseUp(centre, MouseButton.Left);
    }

    private static RawInputModifiers Command => Host.Os == HostOs.MacOS ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private string Song(string name, string title) =>
        TaggedMedia.Mp3(_music, name, new TestTags(Title: title, Artist: "Artist"));

    private IEnumerable<string> ListedTitles() =>
        Enumerable.Range(0, _viewModel.TrackList.Rows.Count)
            .Select(row => _viewModel.TrackList.Rows.Text(row, TitleColumn));

    private int TitleColumn => _viewModel.TrackList.Columns.Select((c, i) => (c, i)).Single(x => x.c.Header == "Title").i;

    [AvaloniaFact]
    public async Task The_three_links_show_only_while_the_library_is_empty()
    {
        var window = ShowWindow();
        string[] links = ["AddFolderLink", "AddFilesLink", "OpenFileLink"];
        Assert.All(links, name => Assert.True(Part<Button>(window, name).IsEffectivelyVisible, name));
        Assert.Equal("Add folder…", Part<Button>(window, "AddFolderLink").Content);
        Assert.Equal("Add files…", Part<Button>(window, "AddFilesLink").Content);
        Assert.Equal("Open file…", Part<Button>(window, "OpenFileLink").Content);

        Song("one.mp3", "One");
        await _viewModel.TrackList.AddCommand.ExecuteAsync(new[] { _music });

        UiWaitUntil(() => links.All(name => !Part<Button>(window, name).IsEffectivelyVisible), "the links hide once the Library has a Track");
        window.Close();
    }

    [AvaloniaFact]
    public void The_add_folder_link_scans_the_picked_folder_without_playing()
    {
        Song("a.mp3", "Alpha");
        TaggedMedia.Flac(Directory.CreateDirectory(Path.Combine(_music, "sub")).FullName, "b.flac", new TestTags(Title: "Beta", Artist: "Artist"));
        _folderPick = _music;
        var window = ShowWindow();

        Click(window, Part<Button>(window, "AddFolderLink"));

        UiWaitUntil(() => _viewModel.TrackList.Rows.Count == 2, "the picked folder's tracks are listed");
        Assert.Equal(["Alpha", "Beta"], ListedTitles().Order(StringComparer.Ordinal));
        Assert.Single(_folderDialogs);
        Assert.False(_folderDialogs[0].AllowMultiple);
        Assert.Equal(PlayerState.NoFile, _player.Current.State);
        window.Close();
    }

    [AvaloniaFact]
    public void Ctrl_or_cmd_shift_o_scans_the_picked_folder()
    {
        Song("a.mp3", "Alpha");
        _folderPick = _music;
        var window = ShowWindow();

        window.KeyPress(Key.O, Command | RawInputModifiers.Shift, PhysicalKey.O, "O");

        UiWaitUntil(() => _viewModel.TrackList.Rows.Count == 1, "the picked folder's track is listed");
        Assert.Single(_folderDialogs);
        Assert.Equal(PlayerState.NoFile, _player.Current.State);
        window.Close();
    }

    [AvaloniaFact]
    public void A_cancelled_folder_picker_adds_nothing()
    {
        Song("a.mp3", "Alpha");
        var window = ShowWindow();

        Click(window, Part<Button>(window, "AddFolderLink"));
        Dispatcher.UIThread.RunJobs();

        Assert.Single(_folderDialogs);
        Assert.True(_viewModel.TrackList.IsEmpty);
        window.Close();
    }

    [AvaloniaFact]
    public void The_add_files_link_adds_the_picked_files_from_a_multi_select_picker_filtered_to_the_scanned_extensions()
    {
        var one = Song("one.mp3", "One");
        Song("not-picked.mp3", "Not picked");
        var two = TaggedMedia.Flac(_music, "two.flac", new TestTags(Title: "Two", Artist: "Artist"));
        _filesPick = [one, two];
        var window = ShowWindow();

        Click(window, Part<Button>(window, "AddFilesLink"));

        UiWaitUntil(() => _viewModel.TrackList.Rows.Count == 2, "the picked files are listed");
        Assert.Equal(["One", "Two"], ListedTitles().Order(StringComparer.Ordinal));
        var options = Assert.Single(_addFilesDialogs);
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
        var window = ShowWindow();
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

    [AvaloniaFact]
    public async Task Ctrl_or_cmd_o_plays_the_picked_file_without_adding_it()
    {
        _openPick = TestMedia.WriteToneWav(_music, "picked.wav", 48000, 96_000);
        var window = ShowWindow();

        window.KeyPress(Key.O, Command, PhysicalKey.O, "o");

        UiWaitUntil(() => _player.Current.State == PlayerState.Playing, "the picked file plays");
        Assert.Equal(_openPick, _player.Current.Path);
        // Read the Library itself, not only the list, which refreshes after a change.
        var list = await _library.ReadTrackListAsync(new TrackListQuery([FieldCode.Title]), TestContext.Current.CancellationToken);
        Assert.Equal(0, list.Count);
        Assert.True(_viewModel.TrackList.IsEmpty);
        Assert.Empty(_folderDialogs);
        Assert.Empty(_addFilesDialogs);
        window.Close();
    }
}
