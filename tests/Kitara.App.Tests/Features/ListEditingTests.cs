using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.App.Commands;
using Kitara.App.Features.PlayingTracks;
using Kitara.App.Theme;
using Kitara.Fields;
using Kitara.Library;
using Kitara.Platform;
using Kitara.Playback;
using Kitara.Tags.Tests;

namespace Kitara.App.Tests.Features;

/// <summary>
/// Changing the <b>Now Playing list</b> in the Playing Tracks panel (dragging, Delete, its context menu
/// and the <b>Commands</b>) and Edit ▸ Undo, headless over the real <b>Library</b> and Player.
/// </summary>
public sealed class ListEditingTests : PlaybackTestBase
{
    private static readonly string[] Titles = ["A", "B", "C", "D", "E", "F"];

    private readonly MainWindowViewModel _viewModel;
    private readonly MainWindow _window;
    private readonly PlayingTracksView _panel;
    private readonly Dictionary<string, TrackId> _tracks = [];

    public ListEditingTests()
    {
        _viewModel = new MainWindowViewModel(_nowPlaying, _library);
        _window = new MainWindow { DataContext = _viewModel, Width = 1280, Height = 800 };
        _window.Show();
        Dispatcher.UIThread.RunJobs();
        _panel = _window.GetVisualDescendants().OfType<PlayingTracksView>().Single();
    }

    public override void Dispose()
    {
        _window.Close();
        _viewModel.Dispose();
        base.Dispose();
    }

    /// <summary>Adds the Tracks A to F, plays <paramref name="titles"/> from <paramref name="start"/> and waits until the panel shows them.</summary>
    private async Task PlayAsync(string titles, char start)
    {
        if (_tracks.Count == 0)
        {
            var music = Directory.CreateDirectory(Path.Combine(_folder, "music")).FullName;
            foreach (var title in Titles) TaggedMedia.Mp3(music, title + ".mp3", new TestTags(Title: title, Artist: "Artist"));
            await _library.ScanAsync([music]);
            var list = await _library.ReadTrackListAsync(new TrackListQuery([FieldCode.Title]));
            for (var row = 0; row < list.Count; row++) _tracks[list.Value(row, FieldCode.Title).Text!] = list.TrackAt(row);
        }

        await _nowPlaying.PlayNowAsync([.. titles.Select(title => _tracks[title.ToString()])], titles.IndexOf(start, StringComparison.Ordinal));
        WaitForRows(titles);
    }

    private string Rows => string.Concat(_panel.Entries.Select(entry => Path.GetFileNameWithoutExtension(entry.Path)));

    private string Selected => string.Concat(Enumerable.Range(0, _panel.RowCount).Where(_panel.IsSelected).Select(row => Rows[row]));

    private char? Playing => _panel.Entries.ToList().FindIndex(entry => entry.Id == _panel.PlayingEntry) is >= 0 and var row ? Rows[row] : null;

    private void WaitForRows(string titles) => UiWaitUntil(() => Rows == titles, $"the panel shows {titles}, not {Rows}");

    private Point PointAt(int row, double fraction = 0.5)
    {
        var bounds = _panel.RowBounds(row);
        return _panel.TranslatePoint(new Point(bounds.Center.X, bounds.Y + (fraction * bounds.Height)), _window)!.Value;
    }

    private void Click(int row, RawInputModifiers modifiers = RawInputModifiers.None, MouseButton button = MouseButton.Left)
    {
        _window.MouseDown(PointAt(row), button, modifiers);
        _window.MouseUp(PointAt(row), button, modifiers);
        Dispatcher.UIThread.RunJobs();
    }

    private void Drag(int row, Point to, bool drops = true)
    {
        _window.MouseDown(PointAt(row, 0.25), MouseButton.Left); // away from a click just before, or it would be a double one
        _window.MouseMove(to, RawInputModifiers.LeftMouseButton);
        Dispatcher.UIThread.RunJobs();
        if (drops) Drop(to);
    }

    private void Drop(Point at)
    {
        _window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        _window.KeyPress(key, modifiers, physical, null);
        Dispatcher.UIThread.RunJobs();
    }

    private static RawInputModifiers CommandKey => Host.Os == HostOs.MacOS ? RawInputModifiers.Meta : RawInputModifiers.Control;

    /// <summary>Opens the panel's context menu on <paramref name="row"/>, looks at it, clicks the item at <paramref name="path"/> and closes it.</summary>
    private void ChooseInMenu(int row, params string[] path)
    {
        Click(row, button: MouseButton.Right);
        var menu = _window.GetVisualDescendants().OfType<ContextMenu>().Single(m => m != _window.ContextMenu);
        IEnumerable<object?> items = menu.Items;
        MenuItem? item = null;
        foreach (var header in path)
        {
            item = items.OfType<MenuItem>().Single(i => (string?)i.Header == header);
            items = item.Items;
        }

        Assert.True(item!.IsEnabled);
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task Dragging_the_selected_rows_moves_them_together_and_they_stay_selected()
    {
        await PlayAsync("ABCDEF", 'C');
        Click(1);
        Click(3, CommandKey);
        Assert.Equal("BD", Selected);

        Drag(3, PointAt(4, 0.8));

        WaitForRows("ACEBDF");
        Assert.Equal(("BD", 'C'), (Selected, Playing));
        Assert.Equal(PlayerState.Playing, _nowPlaying.Current.State);

        Drag(4, PointAt(0, 0.2)); // one press on a selected row, up to the start
        WaitForRows("BDACEF");
        Drag(3, PointAt(5, 0.9)); // the playing one, not selected before
        WaitForRows("BDAEFC");
        Assert.Equal(("C", 'C'), (Selected, Playing));
    }

    [AvaloniaFact]
    public async Task A_press_that_moves_no_row_selects_only()
    {
        await PlayAsync("ABCD", 'A');
        var change = _nowPlaying.Current.LastChange;
        Click(1);
        Click(3, RawInputModifiers.Shift);
        Assert.Equal("BCD", Selected);

        Drag(2, PointAt(2, 0.25) + new Point(2, 2)); // a click with an unsteady hand
        Assert.Equal("C", Selected);

        Drag(2, PointAt(0, 0.1), drops: false);
        Press(Key.Escape, PhysicalKey.Escape);
        Drop(PointAt(0, 0.1));
        Drag(2, PointAt(0) - new Point(600, 0)); // beside the panel
        await _nowPlaying.QueueLastAsync([]);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(("ABCD", "C", change), (Rows, Selected, _nowPlaying.Current.LastChange));
    }

    [AvaloniaFact]
    public async Task While_dragging_a_line_shows_where_the_rows_go()
    {
        await PlayAsync("ABCDEF", 'A');
        bool HasLine(int row)
        {
            var frame = RenderedFrame.Capture(_window);
            var dark = KitaraLight.Tokens.Single(t => t.Key == "K.PanelListFg").Color;
            var y = PointAt(row, 0).Y;
            var line = new Rect(PointAt(row).X - 50, y - 1, 100, 2);
            return frame.Where(line, c => RenderedFrame.Near(dark, c, 24)).Count() >= 100;
        }

        Assert.False(HasLine(4));
        Drag(1, PointAt(3, 0.8), drops: false);
        Assert.True(HasLine(4));
        Assert.False(HasLine(3));
        Drop(PointAt(3, 0.8));
        WaitForRows("ACDBEF");
        Assert.False(HasLine(4));
    }

    [AvaloniaFact]
    public async Task Dragging_below_the_panel_scrolls_it()
    {
        await PlayAsync(string.Concat(Enumerable.Repeat("ABCDEF", 5)), 'A');
        var below = PointAt(0) + new Point(0, 2000);

        Drag(0, below, drops: false);
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!new Rect(_panel.Bounds.Size).Contains(_panel.RowBounds(29).Center))
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out waiting until the end shows");
            await Task.Delay(10, TestContext.Current.CancellationToken); // lets the UI thread's timers run
        }

        Drop(below);

        UiWaitUntil(() => Rows.EndsWith("EFA", StringComparison.Ordinal), "the row is the last");
    }

    [AvaloniaFact]
    public async Task Dragging_in_the_upcoming_view_changes_what_plays_next_also_while_shuffled()
    {
        await PlayAsync("ABCDEF", 'B');
        _nowPlaying.SetShuffle(true);
        _viewModel.PlayingTracks.ToggleShowsUpcoming();
        UiWaitUntil(() => _panel.Entries.Count == 6 && Rows[0] == 'B', "the upcoming view shows");
        var rows = Rows;

        Drag(4, PointAt(0, 0.1)); // no further than behind the playing one

        WaitForRows($"B{rows[4]}{rows[1..4]}{rows[5]}");
        _nowPlaying.Next();
        UiWaitUntil(() => Playing == rows[4], "it plays next");
    }

    [AvaloniaFact]
    public async Task Delete_removes_the_selected_rows_and_selects_the_next()
    {
        await PlayAsync("ABCDEF", 'A');
        Click(1);
        Click(2, CommandKey);

        Press(Key.Delete, PhysicalKey.Delete);
        WaitForRows("ADEF");
        Assert.Equal("D", Selected);
        Press(Key.Delete, PhysicalKey.Delete);
        WaitForRows("AEF");
        Press(Key.End, PhysicalKey.End);
        Press(Key.Delete, PhysicalKey.Delete);
        WaitForRows("AE");
        Assert.Equal("E", Selected);

        Click(0);
        Press(Key.Delete, PhysicalKey.Delete); // the playing one
        WaitForRows("E");
        UiWaitUntil(() => Playing == 'E' && !_panel.IsSilent, "the next plays");
    }

    [AvaloniaFact]
    public async Task Everything_selected_does_not_select_what_is_added_later()
    {
        await PlayAsync("ABC", 'A');
        Click(0);
        Press(Key.A, PhysicalKey.A, CommandKey);
        Assert.Equal("ABC", Selected);
        await _nowPlaying.QueueLastAsync([_tracks["D"]]);
        WaitForRows("ABCD");
        Assert.Equal("ABC", Selected);

        Press(Key.A, PhysicalKey.A, CommandKey);
        Press(Key.Delete, PhysicalKey.Delete);
        WaitForRows("");
        await PlayAsync("EF", 'E');
        Assert.Equal("", Selected);
    }

    [AvaloniaFact]
    public async Task The_menu_removes_entries_takes_them_out_of_the_queue_and_clears()
    {
        await PlayAsync("ABC", 'B');
        await _nowPlaying.QueueNextAsync([_tracks["D"], _tracks["E"]]);
        WaitForRows("ABDEC");

        ChooseInMenu(3, "Remove from Queue");
        UiWaitUntil(() => _nowPlaying.Current.Queued.Count == 1, "one is queued still");
        Assert.Equal("ABDEC", Rows);
        ChooseInMenu(2, "Remove");
        WaitForRows("ABEC");
        ChooseInMenu(1, "List", "Clear List Before Selected");
        WaitForRows("BEC");
        ChooseInMenu(1, "List", "Clear List");
        WaitForRows("");
        Assert.Equal(PlayerState.Playing, _nowPlaying.Current.State);
    }

    [AvaloniaFact]
    public async Task Skip_track_toggles_each_selected_row_which_playback_then_passes_over()
    {
        await PlayAsync("ABCD", 'A');
        string Skipped() => string.Concat(_panel.Entries.Where(entry => _panel.Skipped!.Contains(entry.Id)).Select(entry => Path.GetFileNameWithoutExtension(entry.Path)));

        ChooseInMenu(1, "Skip Track");
        UiWaitUntil(() => Skipped() == "B", "B is skipped");
        Assert.True(_viewModel.PlayingTracks.SelectionForMenu(_panel.SelectedEntries()).IsSkipped);

        Click(2, CommandKey);
        await _window.Commands.RunAsync("PlaybackToggleSkip");
        UiWaitUntil(() => Skipped() == "C", "B is not skipped any more, and C is");

        await _window.Commands.RunAsync("PlaybackNextTrack");
        UiWaitUntil(() => Playing == 'B', "B plays");
        await _window.Commands.RunAsync("PlaybackNextTrack");
        UiWaitUntil(() => Playing == 'D', "D plays");

        await _window.Commands.RunAsync("PlaybackPreviousAlbum"); // none has an album
        _viewModel.PlayingTracks.PlayCommand.Execute(_panel.Entries[2].Id);
        UiWaitUntil(() => Playing == 'C' && Skipped() == "", "C plays and is not skipped any more");

        await _window.Commands.RunAsync("PlaybackPreviousTrack");
        UiWaitUntil(() => Playing == 'B', "B plays");
        Click(3); // or the next would be a double one
        Click(2);
        await _window.Commands.RunAsync("PlaybackToggleSkip");
        await _window.Commands.RunAsync("ViewToggleShowUpcomingTracks");
        WaitForRows("BD");
    }

    [AvaloniaFact]
    public async Task Stop_after_track_in_the_menu_sets_the_row_and_then_clears_it()
    {
        await PlayAsync("ABC", 'A');

        ChooseInMenu(1, "Stop After Track");
        UiWaitUntil(() => _nowPlaying.Current.StopAfter == _panel.Entries[1].Id, "it is set");
        ChooseInMenu(2, "Stop After Track");
        UiWaitUntil(() => _nowPlaying.Current.StopAfter is null, "it is cleared");
    }

    [AvaloniaFact]
    public async Task The_commands_clear_the_list_and_what_comes_before_the_selected_track()
    {
        await PlayAsync("ABCDE", 'C');
        await _window.Commands.RunAsync("NowPlayingListClearBefore"); // nothing is selected
        Click(3);
        Click(1, CommandKey);

        await _window.Commands.RunAsync("NowPlayingListClearBefore");
        WaitForRows("BCDE");
        await _window.Commands.RunAsync("NowPlayingListClear");
        WaitForRows("");
        Assert.Contains(_window.Commands.Visible, command => command.Name == "NowPlayingListClear");
    }

    [AvaloniaFact]
    public async Task Edit_undo_names_the_last_change_and_takes_it_back_once()
    {
        const string None = "Playing Tracks List: No Changes";
        // On macOS the menu is in the menu bar: see the next test.
        var window = new MainWindow { HostOs = HostOs.Windows, DataContext = _viewModel, Width = 1280, Height = 800 };
        window.Show();
        void CloseMenu()
        {
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Dispatcher.UIThread.RunJobs();
        }

        MenuItem Item()
        {
            var item = MainMenuDriver.Find(window, "Edit", "Undo");
            CloseMenu();
            return item.Items.OfType<MenuItem>().Single();
        }

        void Undo(string change)
        {
            MainMenuDriver.Click(window, "Edit", "Undo", change);
            CloseMenu();
        }

        void WaitForChange(string change) => UiWaitUntil(() => _viewModel.PlayingTracks.LastChangeText == change, change);
        Assert.Equal((None, false), ((string?)Item().Header, Item().IsEnabled));

        await PlayAsync("ABCDE", 'C');
        WaitForChange("Playing Tracks List: Reset List: 5");
        await _nowPlaying.QueueNextAsync([_tracks["F"], _tracks["A"]]);
        WaitForChange("Playing Tracks List: Add 2");
        await _nowPlaying.QueueLastAsync([_tracks["F"]]);
        WaitForChange("Playing Tracks List: Add 1");
        Click(0);
        Drag(0, PointAt(1, 0.9));
        WaitForChange("Playing Tracks List: Move 1");
        await _window.Commands.RunAsync("NowPlayingListClear");
        WaitForChange("Playing Tracks List: Clear List");
        Undo("Playing Tracks List: Clear List");
        WaitForRows("BACFADEF");
        Assert.Equal('C', Playing);
        Assert.Equal((None, false), ((string?)Item().Header, Item().IsEnabled));

        Click(0);
        Press(Key.Delete, PhysicalKey.Delete);
        WaitForChange("Playing Tracks List: Remove 1");
        Assert.True(Item().IsEnabled);
        Undo("Playing Tracks List: Remove 1");
        WaitForRows("BACFADEF");
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_macOS_menu_bar_names_the_change_too()
    {
        var window = new MainWindow { DataContext = _viewModel, HostOs = HostOs.MacOS };
        NativeMenuItem Undo() => NativeMenu.GetMenu(window)!.Items.OfType<NativeMenuItem>().Single(i => i.Header == "Edit")
            .Menu!.Items.OfType<NativeMenuItem>().Single(i => i.Header == "Undo").Menu!.Items.OfType<NativeMenuItem>().Single();
        Assert.False(Undo().IsEnabled);

        await PlayAsync("AB", 'A');

        UiWaitUntil(() => Undo() is { Header: "Playing Tracks List: Reset List: 2", IsEnabled: true }, "it names the change");
        window.Close();
    }
}
