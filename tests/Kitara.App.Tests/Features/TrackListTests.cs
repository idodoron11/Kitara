using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.App.Controls.TrackList;
using Kitara.Playback;
using Kitara.Tags.Tests;

namespace Kitara.App.Tests.Features;

/// <summary>
/// The track list in the main window, headless, over a real <b>Library</b> in a temporary folder and
/// the real Player over capture output: adding by drop, playing by double-click, the factory Music
/// columns, scrolling and selection.
/// </summary>
public sealed class TrackListTests : PlaybackTestBase
{
    private readonly MainWindowViewModel _viewModel;
    private readonly string _music;

    public TrackListTests()
    {
        _viewModel = new MainWindowViewModel(_nowPlaying, _library);
        _music = Directory.CreateDirectory(Path.Combine(_folder, "music")).FullName;
    }

    public override void Dispose()
    {
        _viewModel.Dispose();
        base.Dispose();
    }

    private MainWindow ShowWindow(IScrollWake? wake = null)
    {
        var window = new MainWindow { DataContext = _viewModel, ScrollWake = wake ?? IScrollWake.None };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static T Part<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static Point CentreOf(Window window, TrackListView list, Rect rect) =>
        list.TranslatePoint(rect.Center, window)!.Value;

    private async Task<TrackListView> ShowWithTracksAsync(Window window, int count)
    {
        for (var i = 0; i < count; i++)
        {
            TaggedMedia.Mp3(_music, $"{i:000}.mp3", new TestTags(Title: $"Title {i:000}", Artist: "Artist", Album: "Album", TrackNo: (uint)(i + 1)));
        }

        await _viewModel.TrackList.AddCommand.ExecuteAsync(new[] { _music });
        var list = Part<TrackListView>(window, "TrackList");
        UiWaitUntil(() => list.Rows?.Count == count, $"the list shows {count} tracks");
        return list;
    }

    [AvaloniaFact]
    public async Task A_folder_dropped_on_the_track_list_fills_it_in_artist_order_without_playing()
    {
        TaggedMedia.Mp3(_music, "b.mp3", new TestTags(Title: "Second", Artist: "Beta"));
        TaggedMedia.Flac(Directory.CreateDirectory(Path.Combine(_music, "sub")).FullName, "a.flac", new TestTags(Title: "First", Artist: "Alpha"));
        var window = ShowWindow();
        var list = Part<TrackListView>(window, "TrackList");
        Assert.Equal(0, list.Rows?.Count ?? 0);

        var data = new DataTransfer();
        data.Add(DataTransferItem.CreateFile((await window.StorageProvider.TryGetFolderFromPathAsync(_music))!));
        var point = CentreOf(window, list, list.Bounds.WithX(0).WithY(0));
        window.DragDrop(point, RawDragEventType.DragEnter, data, DragDropEffects.Copy);
        window.DragDrop(point, RawDragEventType.DragOver, data, DragDropEffects.Copy);
        window.DragDrop(point, RawDragEventType.Drop, data, DragDropEffects.Copy);

        UiWaitUntil(() => list.Rows?.Count == 2, "the dropped folder's tracks are listed");
        Assert.Equal(["Alpha", "Beta"], [list.Rows!.Text(0, ColumnOf(list, "Artist")), list.Rows.Text(1, ColumnOf(list, "Artist"))]);
        Assert.Equal("First", list.Rows.Text(0, ColumnOf(list, "Title")));
        Assert.Equal(PlayerState.NoFile, _player.Current.State);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_multi_value_artist_shows_its_values_joined_with_semicolons()
    {
        TaggedMedia.Edit(TaggedMedia.Tone(_music, "list.mp3"), file =>
        {
            var id3 = file.Tag<TagLib.Id3v2.Tag>(TagLib.TagTypes.Id3v2);
            id3.Version = 3;
            id3.SetTextFrame("TIT2", "Song");
            id3.SetTextFrame("TPE1", "AC/DC", "Second Artist;Third Artist");
        });
        var window = ShowWindow();
        var list = Part<TrackListView>(window, "TrackList");

        await _viewModel.TrackList.AddCommand.ExecuteAsync(new[] { _music });

        UiWaitUntil(() => list.Rows?.Count == 1, "the track is listed");
        Assert.Equal("AC/DC; Second Artist; Third Artist", list.Rows!.Text(0, ColumnOf(list, "Artist")));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Double_clicking_a_track_plays_it_and_the_player_bar_shows_artist_and_title()
    {
        var window = ShowWindow();
        var list = await ShowWithTracksAsync(window, 3);
        var expected = Path.Combine(_music, "001.mp3");

        var point = CentreOf(window, list, list.RowBounds(1));
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);

        UiWaitUntil(() => _player.Current.State == PlayerState.Playing && _viewModel.PlayerBar.IsPlaying, "the double-clicked track plays");
        Assert.Equal(expected, _player.Current.Path);
        UiWaitUntil(() => _capture.Drain(new float[4800 * 2]) > 0, "the output receives the track's audio");
        Assert.Equal("Artist - Title 001", Part<TextBlock>(window, "DisplayNameText").Text);
        Assert.Equal(list.Rows!.Tracks, _nowPlaying.Current.Entries.Select(entry => entry.Track!.Value)); // the whole view
        Assert.Equal(_nowPlaying.Current.Entries[1], _nowPlaying.Current.Playing!.Entry);
        window.Close();
    }

    [AvaloniaFact]
    public void The_list_has_the_factory_music_columns_with_their_factory_widths()
    {
        var window = ShowWindow();
        var list = Part<TrackListView>(window, "TrackList");

        Assert.Equal(
            [("", 16.0), ("Artist", 120), ("Title", 160), ("Album", 110), ("Year", 40), ("Genre", 130), ("Rating", 75), ("Time", 45)],
            list.Columns!.Select(c => (c.Header, c.Width)));
        Assert.Equal(HorizontalAlignment.Right, list.Columns!.Single(c => c.Header == "Time").Alignment);
        Assert.All(list.Columns!.Where(c => c.Header != "Time"), c => Assert.Equal(HorizontalAlignment.Left, c.Alignment));
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_mouse_wheel_and_the_scroll_bar_scroll_the_list()
    {
        var window = ShowWindow();
        var list = await ShowWithTracksAsync(window, 60);
        Assert.Equal(0, list.VerticalOffset);

        window.MouseWheel(CentreOf(window, list, list.RowBounds(2)), new Vector(0, -1));
        Dispatcher.UIThread.RunJobs();
        var afterWheel = list.VerticalOffset;
        Assert.True(afterWheel > 0, "the wheel scrolls down");

        var bar = Part<ScrollBar>(window, "TrackListScrollBar");
        var low = bar.TranslatePoint(new Point(bar.Bounds.Width / 2, bar.Bounds.Height - 30), window)!.Value;
        window.MouseDown(low, MouseButton.Left);
        window.MouseUp(low, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.True(list.VerticalOffset > afterWheel, "a click low on the scroll bar pages down");
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_click_selects_the_row_in_the_selection_colour()
    {
        var window = ShowWindow();
        var list = await ShowWithTracksAsync(window, 3);
        var row = list.RowBounds(2);
        // A point in the row's blank area: the middle of the Genre column (no genre set).
        var genre = ColumnOf(list, "Genre");
        var genreX = list.ColumnWidths.Take(genre).Sum() + (list.ColumnWidths[genre] / 2);
        var blank = list.TranslatePoint(new Point(genreX, row.Center.Y), window)!.Value;
        Assert.NotEqual(Color.Parse("#F5ECAC"), PixelAt(window, blank));

        window.MouseDown(blank, MouseButton.Left);
        window.MouseUp(blank, MouseButton.Left);

        UiWaitUntil(() => Near(Color.Parse("#F5ECAC"), PixelAt(window, blank)), "the clicked row takes the selection colour");
        Assert.False(Near(Color.Parse("#F5ECAC"), PixelAt(window, list.TranslatePoint(list.RowBounds(1).Center.WithX(genreX), window)!.Value)));
        Assert.Equal(PlayerState.NoFile, _player.Current.State);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_click_redraws_only_the_rows_whose_selection_changed()
    {
        var window = ShowWindow();
        var list = await ShowWithTracksAsync(window, 12);
        RenderFrame();
        var point = CentreOf(window, list, list.RowBounds(3));

        var before = list.RowsDrawn;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        RenderFrame();
        Assert.Equal(1, list.RowsDrawn - before); // the newly selected row

        before = list.RowsDrawn;
        point = CentreOf(window, list, list.RowBounds(5));
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        RenderFrame();
        Assert.Equal(2, list.RowsDrawn - before); // the old and the new selected row
        window.Close();
    }

    [AvaloniaFact]
    public async Task Scrolling_wakes_the_wake_up_timer_and_a_click_does_not()
    {
        var wake = new CountingWake();
        var window = ShowWindow(wake);
        var list = await ShowWithTracksAsync(window, 60);

        var point = CentreOf(window, list, list.RowBounds(2));
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, wake.Pokes);

        window.MouseWheel(point, new Vector(0, -1));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, wake.Pokes);

        Part<ScrollBar>(window, "TrackListScrollBar").Value += 50;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, wake.Pokes);

        // Once scrolling stops, nothing pokes it any more (the wake stops by itself).
        RenderFrame();
        Thread.Sleep(100);
        RenderFrame();
        Assert.Equal(2, wake.Pokes);
        window.Close();
    }

    private static void RenderFrame()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    private sealed class CountingWake : IScrollWake
    {
        public int Pokes { get; private set; }

        public void Poke() => Pokes++;
    }

    private static int ColumnOf(TrackListView list, string header) =>
        list.Columns!.Select((c, i) => (c, i)).Single(x => x.c.Header == header).i;

    private static bool Near(Color expected, Color actual) =>
        Math.Abs(expected.R - actual.R) <= 8 && Math.Abs(expected.G - actual.G) <= 8 && Math.Abs(expected.B - actual.B) <= 8;

    private static Color PixelAt(Window window, Point point)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var frame = window.CaptureRenderedFrame()!;
        var pixels = new byte[4];
        var handle = System.Runtime.InteropServices.GCHandle.Alloc(pixels, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            frame.CopyPixels(new PixelRect((int)point.X, (int)point.Y, 1, 1), handle.AddrOfPinnedObject(), 4, 4);
        }
        finally
        {
            handle.Free();
        }

        return frame.Format == PixelFormat.Rgba8888
            ? Color.FromRgb(pixels[0], pixels[1], pixels[2])
            : Color.FromRgb(pixels[2], pixels[1], pixels[0]);
    }
}
