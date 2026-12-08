using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.Audio;
using Kitara.Audio.Tests;
using Kitara.Playback;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests.Features;

/// <summary>
/// Opening a file from the main window, headless, with real Playback and Audio over capture output:
/// the empty content area's hint and link, drops, and the file dialog. The OS file dialog is the one
/// thing stood in for (<see cref="MainWindow.ShowOpenFileDialog"/>).
/// </summary>
public sealed class OpeningTests : IDisposable
{
    private readonly string _folder = TestMedia.TempFolder();
    private readonly CaptureAudioOutput _capture = new();
    private readonly AudioEngine _engine;
    private readonly Player _player;
    private readonly MainWindowViewModel _viewModel;
    private readonly List<FilePickerOpenOptions> _dialogs = [];
    private string? _dialogPick;

    public OpeningTests()
    {
        _engine = new AudioEngine(_capture, NullLogger<AudioEngine>.Instance);
        _player = new Player(_engine, NullLogger<Player>.Instance);
        _viewModel = new MainWindowViewModel(_player);
    }

    public void Dispose()
    {
        _viewModel.Dispose();
        _player.Dispose();
        _engine.Dispose();
        _capture.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private MainWindow ShowWindow()
    {
        var window = new MainWindow
        {
            DataContext = _viewModel,
            ShowOpenFileDialog = options =>
            {
                _dialogs.Add(options);
                return Task.FromResult(_dialogPick);
            },
        };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static void UiWaitUntil(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"timed out waiting until {what}");
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
    }

    private static T Part<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static void Click(Window window, Control control)
    {
        var centre = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(centre, MouseButton.Left);
        window.MouseUp(centre, MouseButton.Left);
    }

    [AvaloniaFact]
    public async Task The_empty_area_shows_the_hint_until_a_file_is_open_and_then_the_files_name()
    {
        var window = ShowWindow();
        var hint = Part<Control>(window, "OpenHint");
        var name = Part<TextBlock>(window, "OpenFileNameText");
        Assert.True(hint.IsEffectivelyVisible);
        Assert.False(name.IsEffectivelyVisible);
        Assert.Contains("Open file", Part<Button>(window, "OpenFileLink").Content?.ToString());

        await _viewModel.OpenCommand.ExecuteAsync(TestMedia.WriteToneWav(_folder, "Some Song.wav", 48000, 96_000));
        UiWaitUntil(() => _player.Current.State == PlayerState.Playing && !hint.IsEffectivelyVisible, "the hint is hidden");

        Assert.True(name.IsEffectivelyVisible);
        Assert.Equal("Some Song.wav", name.Text);
        window.Close();
    }

    [AvaloniaFact]
    public void The_link_opens_the_file_dialog_and_plays_the_picked_file()
    {
        var window = ShowWindow();
        _dialogPick = TestMedia.WriteToneWav(_folder, "picked.wav", 48000, 96_000);

        Click(window, Part<Button>(window, "OpenFileLink"));

        UiWaitUntil(() => _player.Current.State == PlayerState.Playing, "the picked file plays");
        Assert.Equal(_dialogPick, _player.Current.Path);
        Assert.Single(_dialogs);
        window.Close();
    }

    [AvaloniaFact]
    public void The_link_and_ctrl_or_cmd_o_open_the_same_dialog_filtered_to_supported_files_with_all_files_offered()
    {
        var window = ShowWindow();

        Click(window, Part<Button>(window, "OpenFileLink"));
        window.KeyPress(Key.O, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control, PhysicalKey.O, "o");
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(2, _dialogs.Count);
        foreach (var options in _dialogs)
        {
            Assert.False(options.AllowMultiple);
            var filters = options.FileTypeFilter!;
            Assert.True(filters.Count >= 2);
            // The first filter is the default: every supported extension, nothing else.
            Assert.Equal(SupportedFiles.Extensions.Select(e => "*" + e).Order(), filters[0].Patterns!.Order());
            Assert.Contains("*.flac", filters[0].Patterns!);
            Assert.Contains(filters, f => f.Patterns is { } p && p.Contains("*.*"));
        }
        Assert.Equal(_dialogs[0].FileTypeFilter![0].Name, _dialogs[1].FileTypeFilter![0].Name);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_drop_of_a_folder_an_unsupported_file_and_two_supported_files_opens_the_first_supported_file()
    {
        var window = ShowWindow();
        var folder = Directory.CreateDirectory(Path.Combine(_folder, "Album.flac")).FullName; // a folder, even if named like a file
        var unsupported = Path.Combine(_folder, "cover.jpg");
        File.WriteAllBytes(unsupported, [1, 2, 3]);
        var first = TestMedia.WriteToneWav(_folder, "first.wav", 48000, 96_000);
        var second = TestMedia.WriteToneWav(_folder, "second.wav", 48000, 96_000);

        var data = new DataTransfer();
        data.Add(DataTransferItem.CreateFile((await window.StorageProvider.TryGetFolderFromPathAsync(folder))!));
        data.Add(DataTransferItem.CreateFile((await window.StorageProvider.TryGetFileFromPathAsync(unsupported))!));
        data.Add(DataTransferItem.CreateFile((await window.StorageProvider.TryGetFileFromPathAsync(first))!));
        data.Add(DataTransferItem.CreateFile((await window.StorageProvider.TryGetFileFromPathAsync(second))!));
        var point = new Point(window.Bounds.Width / 2, window.Bounds.Height / 3);

        window.DragDrop(point, RawDragEventType.DragEnter, data, DragDropEffects.Copy);
        window.DragDrop(point, RawDragEventType.DragOver, data, DragDropEffects.Copy);
        window.DragDrop(point, RawDragEventType.Drop, data, DragDropEffects.Copy);

        UiWaitUntil(() => _player.Current.State == PlayerState.Playing, "the dropped file plays");
        Assert.Equal(first, _player.Current.Path);
        window.Close();
    }
}
