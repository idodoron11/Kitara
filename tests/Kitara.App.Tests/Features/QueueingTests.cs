using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.App.Controls.TrackList;
using Kitara.App.Features.NowPlaying;
using Kitara.Fields;
using Kitara.Platform;
using Kitara.Playback;
using Kitara.Settings;
using Kitara.Tags.Tests;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests.Features;

/// <summary>
/// The track list's selected <b>Tracks</b>, its context menu and the play and queue <b>Commands</b>, headless
/// over a real <b>Library</b> and real Playback.
/// </summary>
public sealed partial class QueueingTests : PlaybackTestBase
{
    private static readonly RawInputModifiers Command = Host.Os == HostOs.MacOS ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private readonly MainWindowViewModel _viewModel;
    private readonly MainWindow _window;
    private readonly TrackListView _list;
    private readonly SettingsStore _settings;

    public QueueingTests()
    {
        _settings = SettingsStore.Open(Path.Combine(_folder, "settings"), NullLogger<SettingsStore>.Instance);
        _viewModel = new MainWindowViewModel(_nowPlaying, _library);
        _window = new MainWindow { DataContext = _viewModel, Width = 1280, Height = 800, Settings = _settings };
        _window.Show();
        Dispatcher.UIThread.RunJobs();
        _list = _window.GetVisualDescendants().OfType<TrackListView>().Single(c => c.Name == "TrackList");
    }

    public override void Dispose()
    {
        _window.Close();
        _viewModel.Dispose();
        _settings.Dispose();
        base.Dispose();
    }

    /// <summary>Lists the Tracks A1, A2, B1, B2 and Loose (which has no album), in that order.</summary>
    private async Task FillAsync()
    {
        var music = Directory.CreateDirectory(Path.Combine(_folder, "music")).FullName;
        foreach (var (title, artist, album, track) in new[]
        {
            ("A1", "1", "A", 1u), ("A2", "1", "A", 2u), ("B1", "2", "B", 1u), ("B2", "2", "B", 2u), ("Loose", "3", null, 0u),
        })
        {
            TaggedMedia.Mp3(music, title + ".mp3", new TestTags(Title: title, Artist: artist, Album: album, TrackNo: track));
        }

        await _viewModel.TrackList.AddCommand.ExecuteAsync(new[] { music });
        UiWaitUntil(() => _list.Rows?.Count == 5, "the tracks are listed");
        Dispatcher.UIThread.RunJobs();
    }

    private Point PointOf(int row) => _list.TranslatePoint(_list.RowBounds(row).Center, _window)!.Value;

    private void Click(int row, RawInputModifiers modifiers = RawInputModifiers.None, MouseButton button = MouseButton.Left)
    {
        _window.MouseDown(PointOf(row), button, modifiers);
        _window.MouseUp(PointOf(row), button, modifiers);
        Dispatcher.UIThread.RunJobs();
    }

    private int[] Selected => [.. Enumerable.Range(0, _list.Rows!.Count).Where(_list.IsSelected)];

    /// <summary>The items of the context menu open over the track list; none when it is not open.</summary>
    private MenuItem[] MenuShown => [.. _window.GetVisualDescendants().OfType<ContextMenu>().Where(m => m != _window.ContextMenu).SelectMany(m => m.Items.OfType<MenuItem>())];

    private void Choose(string header)
    {
        MenuShown.Single(i => (string?)i.Header == header).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        CloseMenu();
    }

    private void CloseMenu()
    {
        _window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Dispatcher.UIThread.RunJobs();
    }

    private void WaitForList(params string[] titles) => UiWaitUntil(
        () => _nowPlaying.Current.Entries.Select(entry => Path.GetFileNameWithoutExtension(entry.Path)).SequenceEqual(titles),
        $"the list is {string.Join(", ", titles)}");

    [AvaloniaFact]
    public async Task The_selected_tracks_are_read_in_view_order_whatever_order_they_were_clicked_in()
    {
        await FillAsync();
        Assert.Empty(_list.SelectedTracks);

        Click(3);
        Click(0, Command);
        Click(2, Command);
        var taken = _list.SelectedTracks;
        Click(4);

        Assert.Equal(new[] { 0, 2, 3 }.Select(_list.Rows!.TrackAt), taken); // as when it was taken
        Assert.Equal(0, taken.FirstRow);
        Assert.Equal([_list.Rows!.TrackAt(4)], _list.SelectedTracks);
    }

    [AvaloniaFact]
    public async Task Selecting_all_gives_the_views_own_list_and_a_track_can_be_taken_out()
    {
        await FillAsync();

        _list.SelectAll();
        Assert.True(_list.SelectedTracks.IsAll);
        Assert.Equal(_list.Rows!.Tracks, _list.SelectedTracks);

        Click(0, Command);
        Assert.False(_list.SelectedTracks.IsAll);
        Assert.Equal(_list.Rows.Tracks.Skip(1), _list.SelectedTracks);
    }

    [AvaloniaFact]
    public async Task A_right_click_selects_an_unselected_row_and_keeps_a_selection_it_is_on()
    {
        await FillAsync();
        Click(0);
        Click(2, Command);

        Click(2, button: MouseButton.Right);
        Assert.Equal([0, 2], Selected);
        Assert.NotEmpty(MenuShown);
        CloseMenu();
        Assert.Empty(MenuShown);

        Click(3, button: MouseButton.Right);
        Assert.Equal([3], Selected);
        Assert.NotEmpty(MenuShown);
    }

    [AvaloniaFact]
    public async Task The_context_menu_shows_the_actions_that_work_with_their_hotkeys()
    {
        await FillAsync();

        Click(0, button: MouseButton.Right);

        var gesture = Host.Os == HostOs.MacOS ? KeyModifiers.Meta : KeyModifiers.Control;
        Assert.Equal(
            [
                ("Play Now", new KeyGesture(Key.Enter, KeyModifiers.Alt)), ("Queue Next", new KeyGesture(Key.Enter, gesture | KeyModifiers.Shift)),
                ("Queue Last", new KeyGesture(Key.Enter, gesture)), ("Play Album Now", null), ("Queue Album Next", null), ("Play Shuffled", null),
            ],
            MenuShown.Select(i => ((string?)i.Header, i.InputGesture)));
        Assert.All(MenuShown, i => Assert.True(i.IsEnabled));
    }

    [AvaloniaFact]
    public async Task The_album_items_are_disabled_when_the_first_selected_track_has_no_album()
    {
        await FillAsync();

        Click(4, button: MouseButton.Right);

        Assert.Equal(["Play Album Now", "Queue Album Next"], MenuShown.Where(i => !i.IsEnabled).Select(i => (string?)i.Header));
    }

    [AvaloniaFact]
    public async Task Below_the_rows_and_on_the_header_the_windows_own_menu_opens()
    {
        await FillAsync();
        Click(0);

        foreach (var row in new[] { 8, -1 }) // below the last row; the header sits where row -1 would be
        {
            Click(row, button: MouseButton.Right);
            Assert.Empty(MenuShown);
            Assert.True(_window.ContextMenu!.IsOpen);
            _window.ContextMenu.Close();
            Dispatcher.UIThread.RunJobs();
        }

        Assert.Equal([0], Selected);
    }

    [AvaloniaFact]
    public async Task The_menu_key_opens_the_menu_for_the_selection()
    {
        await FillAsync();
        Click(1);

        _window.KeyPress(Key.Apps, RawInputModifiers.None, PhysicalKey.ContextMenu, null);
        _window.KeyRelease(Key.Apps, RawInputModifiers.None, PhysicalKey.ContextMenu, null);
        Dispatcher.UIThread.RunJobs();

        Assert.NotEmpty(MenuShown);
        Assert.Equal([1], Selected);
    }

    [AvaloniaFact]
    public async Task The_menu_queues_the_selected_tracks_next_and_last_and_the_album_next()
    {
        _settings.Set(PlayActionSettings.Duplicates, DuplicateWarning.AddAll);
        await FillAsync();
        await _nowPlaying.PlayNowAsync([.. _list.Rows!.Tracks.Take(3)], 0);

        Click(4, button: MouseButton.Right);
        Choose("Queue Last");
        WaitForList("A1", "A2", "B1", "Loose");

        Click(2);
        Click(3, Command);
        Click(3, button: MouseButton.Right);
        Choose("Queue Album Next"); // after the rest of album A
        WaitForList("A1", "A2", "B1", "B2", "B1", "Loose");

        Click(4, button: MouseButton.Right);
        Choose("Queue Next");
        WaitForList("A1", "A2", "B1", "B2", "Loose", "B1", "Loose");
        Assert.Equal("A1", _nowPlaying.Current.Playing!.Fields[FieldCode.Title].Text);
    }

    [AvaloniaFact]
    public async Task The_hotkeys_queue_the_selected_tracks_and_play_starts_the_list()
    {
        await FillAsync();
        var ran = new List<string>();
        _window.Commands.Ran += (_, name) => ran.Add(name);

        _window.KeyPress(Key.Enter, Command, PhysicalKey.Enter, null); // nothing selected
        _list.Focus();
        Click(0);
        _window.KeyPress(Key.Enter, Command, PhysicalKey.Enter, null);
        WaitForList("A1");
        Click(1);
        Click(2, Command);
        _window.KeyPress(Key.Enter, Command | RawInputModifiers.Shift, PhysicalKey.Enter, null);
        WaitForList("A2", "B1", "A1");

        Assert.Equal(["PlaybackPlayLast", "PlaybackPlayLast", "PlaybackPlayNext"], ran);
        Assert.Equal(PlayerState.NoFile, _nowPlaying.Current.State);
        UiWaitUntil(() => _viewModel.PlayerBar.PlayPauseCommand.CanExecute(null), "Play can start the list");
        await _window.Commands.RunAsync("PlaybackPlayPause");
        UiWaitUntil(() => _viewModel.PlayerBar is { IsPlaying: true, DisplayName: "1 - A2" }, "the first entry plays");
    }

    [AvaloniaFact]
    public void Without_a_library_shown_the_queue_commands_do_nothing()
    {
        var window = new MainWindow();

        Assert.True(window.Commands.RunAsync("PlaybackPlayNext").Result);
    }
}
