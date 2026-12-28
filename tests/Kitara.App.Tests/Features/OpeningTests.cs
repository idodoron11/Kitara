using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Kitara.Audio;
using Kitara.Audio.Tests;
using Kitara.Platform;
using Kitara.Playback;

namespace Kitara.App.Tests.Features;

/// <summary>
/// Opening a file from the main window, headless, with real Playback and Audio over capture output:
/// the empty content area's hint, drops, and File ▸ Open Stream… with its file dialog. The OS file
/// dialog is the one thing stood in for (<see cref="MainWindow.ShowOpenFileDialog"/>). The menu is
/// driven through the menu button, so the window draws the Windows frame.
/// </summary>
public sealed class OpeningTests : MainWindowTestBase
{
    [AvaloniaFact]
    public async Task The_hint_shows_while_the_library_is_empty_even_with_a_file_open()
    {
        var window = ShowWindow(HostOs.Windows);
        var hint = Part<TextBlock>(window, "OpenHint");
        Assert.True(hint.IsEffectivelyVisible);
        Assert.Contains("drop music", hint.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("File menu", hint.Text, StringComparison.Ordinal);

        // Opening a file plays it without adding it, so the Library stays empty.
        await _viewModel.OpenCommand.ExecuteAsync(TestMedia.WriteToneWav(_folder, "Some Song.wav", 48000, 96_000));
        UiWaitUntil(() => _player.Current.State == PlayerState.Playing, "the file plays");
        Dispatcher.UIThread.RunJobs();
        Assert.True(hint.IsEffectivelyVisible);
        Assert.Equal("Some Song.wav", _viewModel.PlayerBar.DisplayName);

        TestMedia.WriteToneWav(_music, "Added.wav", 48000, 96_000);
        await AddMusicAsync(1);
        UiWaitUntil(() => !hint.IsEffectivelyVisible, "the hint is hidden once the Library has a Track");
        window.Close();
    }

    [AvaloniaFact]
    public async Task Open_stream_from_the_file_menu_plays_the_picked_file_without_adding_it()
    {
        var window = ShowWindow(HostOs.Windows);
        _pickers.FileToOpen = TestMedia.WriteToneWav(_folder, "picked.wav", 48000, 96_000);

        MainMenuDriver.Click(window, "File", "Open Stream…");

        UiWaitUntil(() => _player.Current.State == PlayerState.Playing, "the picked file plays");
        Assert.Equal(_pickers.FileToOpen, _player.Current.Path);
        UiWaitUntil(() => _nowPlaying.Current.Entries.SingleOrDefault()?.Path == _pickers.FileToOpen, "the file is the only Entry");
        Assert.Single(_pickers.OpenFileDialogs);
        var list = await _library.ReadTrackListAsync(new Kitara.Library.TrackListQuery([Kitara.Fields.FieldCode.Title]), TestContext.Current.CancellationToken);
        Assert.Equal(0, list.Count);
        Assert.True(_viewModel.TrackList.IsEmpty);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Open_streams_dialog_is_filtered_to_supported_files_with_all_files_offered()
    {
        var window = ShowWindow(HostOs.Windows);

        await window.Commands.RunAsync("FileOpenUrl");

        var options = Assert.Single(_pickers.OpenFileDialogs);
        Assert.False(options.AllowMultiple);
        var filters = options.FileTypeFilter!;
        Assert.True(filters.Count >= 2);
        // The first filter is the default: every supported extension, nothing else.
        Assert.Equal(SupportedFiles.Extensions.Select(e => "*" + e).Order(), filters[0].Patterns!.Order());
        Assert.Contains("*.flac", filters[0].Patterns!);
        Assert.Contains(filters, f => f.Patterns is { } p && p.Contains("*.*"));
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_drop_outside_the_track_list_of_a_folder_an_unsupported_file_and_two_supported_files_opens_the_first_supported_file()
    {
        var window = ShowWindow(HostOs.Windows);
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
        // On the player bar's display panel: outside the track list, so milestone 01's play-on-drop applies.
        var panel = Part<Control>(window, "DisplayPanel");
        var point = panel.TranslatePoint(new Point(4, panel.Bounds.Height / 2), window)!.Value;

        window.DragDrop(point, RawDragEventType.DragEnter, data, DragDropEffects.Copy);
        window.DragDrop(point, RawDragEventType.DragOver, data, DragDropEffects.Copy);
        window.DragDrop(point, RawDragEventType.Drop, data, DragDropEffects.Copy);

        UiWaitUntil(() => _player.Current.State == PlayerState.Playing, "the dropped file plays");
        Assert.Equal(first, _player.Current.Path);
        UiWaitUntil(() => _nowPlaying.Current.Entries.SingleOrDefault()?.Path == first, "the file is the only Entry");
        Assert.True(_viewModel.TrackList.IsEmpty, "nothing was added to the Library");
        window.Close();
    }
}
