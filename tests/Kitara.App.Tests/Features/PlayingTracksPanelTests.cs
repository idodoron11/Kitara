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
using Kitara.App.Controls.TrackList;
using Kitara.App.Features.NowPlaying;
using Kitara.App.Features.PlayingTracks;
using Kitara.App.Frame;
using Kitara.App.Theme;
using Kitara.Audio.Tests;
using Kitara.Fields;
using Kitara.Library;
using Kitara.Platform;
using Kitara.Playback;
using Kitara.Settings;
using Kitara.Tags.Tests;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests.Features;

/// <summary>
/// The Playing Tracks panel in the main window, headless over the real <b>Library</b> and Player: what
/// its rows show, playing from it, its view of <b>Upcoming entries</b>, the highlights, playback that
/// follows the cursor, its width, and a list of 100,000 <b>Entries</b>.
/// </summary>
public sealed class PlayingTracksPanelTests : PlaybackTestBase
{
    private readonly SettingsStore _settings;
    private readonly CountingLibrary _counted;
    private readonly MainWindowViewModel _viewModel;
    private readonly string _music;

    public PlayingTracksPanelTests()
    {
        _settings = SettingsStore.Open(Path.Combine(_folder, "settings"), NullLogger<SettingsStore>.Instance);
        _counted = new CountingLibrary(_library);
        _viewModel = new MainWindowViewModel(_nowPlaying, _counted, _settings);
        _music = Directory.CreateDirectory(Path.Combine(_folder, "music")).FullName;
    }

    public override void Dispose()
    {
        _viewModel.Dispose();
        _settings.Dispose();
        base.Dispose();
    }

    /// <summary>The real Library, noting how many <b>Tracks</b> each batch of <b>Fields</b> was asked for.</summary>
    private sealed class CountingLibrary(ILibrary inner) : ILibrary
    {
        public List<int> Batches { get; } = [];

        public string Folder => inner.Folder;

        public Task<IReadOnlyDictionary<TrackId, FieldValues>> ReadFieldsAsync(IReadOnlyList<TrackId> tracks, IReadOnlyList<FieldCode> fields, CancellationToken cancellationToken = default)
        {
            Batches.Add(tracks.Count);
            return inner.ReadFieldsAsync(tracks, fields, cancellationToken);
        }

        public event EventHandler<LibraryChange>? Changed
        {
            add => inner.Changed += value;
            remove => inner.Changed -= value;
        }

        public event EventHandler<ScanProgress>? ScanProgressed
        {
            add => inner.ScanProgressed += value;
            remove => inner.ScanProgressed -= value;
        }

        public Task<ScanSummary> ScanAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken = default) => inner.ScanAsync(paths, cancellationToken);
        public Task<TrackList> ReadTrackListAsync(TrackListQuery query, CancellationToken cancellationToken = default) => inner.ReadTrackListAsync(query, cancellationToken);
        public Task<IReadOnlyDictionary<TrackId, string>> FindPathsAsync(IReadOnlyList<TrackId> tracks, CancellationToken cancellationToken = default) => inner.FindPathsAsync(tracks, cancellationToken);
        public Task<IReadOnlyList<KeyValuePair<TrackId, FieldValues>>> ReadAllFieldsAsync(IReadOnlyList<FieldCode> fields, CancellationToken cancellationToken = default) => inner.ReadAllFieldsAsync(fields, cancellationToken);
        public Task<FieldValues> ReadFieldsAsync(TrackId track, IReadOnlyList<FieldCode> fields, CancellationToken cancellationToken = default) => inner.ReadFieldsAsync(track, fields, cancellationToken);
        public Task<IReadOnlyList<TrackId>> FindTracksKeptInSequenceAsync(CancellationToken cancellationToken = default) => inner.FindTracksKeptInSequenceAsync(cancellationToken);
        public Task<IReadOnlyList<TrackId>> FindAlbumTracksAsync(TrackId track, CancellationToken cancellationToken = default) => inner.FindAlbumTracksAsync(track, cancellationToken);
        public Task<FieldValues> ReadFileFieldsAsync(string path, CancellationToken cancellationToken = default) => inner.ReadFileFieldsAsync(path, cancellationToken);
        public Task<SavedNowPlaying> ReadNowPlayingAsync(CancellationToken cancellationToken = default) => inner.ReadNowPlayingAsync(cancellationToken);
        public Task SaveNowPlayingAsync(SavedNowPlaying nowPlaying) => inner.SaveNowPlayingAsync(nowPlaying);
        public Task SaveQueuedAsync(IReadOnlyList<int> queued, SavedPlayback playback) => inner.SaveQueuedAsync(queued, playback);
        public Task SaveRemovedAsync(IReadOnlyList<int> removed, IReadOnlyList<int> queued, IReadOnlyList<int> skipped, SavedPlayback playback) => inner.SaveRemovedAsync(removed, queued, skipped, playback);
        public Task SaveSkippedAsync(IReadOnlyList<int> skipped, SavedPlayback playback) => inner.SaveSkippedAsync(skipped, playback);
        public Task SavePlaybackAsync(SavedPlayback playback) => inner.SavePlaybackAsync(playback);
        public void Dispose() { } // the test class owns the inner one
    }

    private MainWindow ShowWindow(double width = 1280)
    {
        var window = new MainWindow { DataContext = _viewModel, Settings = _settings, Width = width, Height = 800 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static PlayingTracksView PanelOf(Window window) => window.GetVisualDescendants().OfType<PlayingTracksView>().Single();

    private static TrackListView TracksOf(Window window) => window.GetVisualDescendants().OfType<TrackListView>().Single();

    private static string? HeaderOf(Window window) => window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "PlayingTracksTitle").Text;

    private static Color Token(string key) => KitaraLight.Tokens.Single(t => t.Key == key).Color;

    /// <summary>Adds a Track per title to the Library and waits until the track list, sorted by title, shows them.</summary>
    private async Task<IReadOnlyList<TrackId>> AddAsync(params string[] titles)
    {
        foreach (var title in titles) TaggedMedia.Mp3(_music, title + ".mp3", new TestTags(Title: title, Artist: "Artist of " + title, Album: "Album", TrackNo: (uint)(Array.IndexOf(titles, title) + 1)));
        await _viewModel.TrackList.AddCommand.ExecuteAsync(new[] { _music });
        UiWaitUntil(() => _viewModel.TrackList.Rows.Count == titles.Length, "the tracks are listed");
        return _viewModel.TrackList.Rows.Tracks;
    }

    private static string[] TitlesOf(PlayingTracksView panel) => [.. panel.Entries.Select(entry => panel.Texts!.Of(entry).Title)];

    private static void WaitForTitles(PlayingTracksView panel, params string[] titles) =>
        UiWaitUntil(() => TitlesOf(panel).SequenceEqual(titles), $"the panel shows {string.Join(", ", titles)}");

    private static void WaitUntilPlays(PlayingTracksView panel, int row) =>
        UiWaitUntil(() => panel.Entries.Count > row && panel.PlayingEntry == panel.Entries[row].Id && !panel.IsSilent, $"row {row} plays");

    private static Rect RectOf(RowsView list, int row)
    {
        var bounds = list.RowBounds(row);
        return new Rect(list.TranslatePoint(bounds.Position, TopLevel.GetTopLevel(list)!)!.Value, bounds.Size);
    }

    private static void Click(RowsView list, int row, int times = 1, MouseButton button = MouseButton.Left)
    {
        var window = (Window)TopLevel.GetTopLevel(list)!;
        for (var i = 0; i < times; i++)
        {
            window.MouseDown(RectOf(list, row).Center, button);
            window.MouseUp(RectOf(list, row).Center, button);
        }

        Dispatcher.UIThread.RunJobs();
    }

    private static void Press(Window window, Key key, PhysicalKey physical)
    {
        window.KeyPress(key, RawInputModifiers.None, physical, null);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Renders until nothing waits to be drawn: a change made while a frame is on its way is drawn with the next one.</summary>
    private static void RenderFrames()
    {
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    private static int[] SelectedIn(RowsView list) => [.. Enumerable.Range(0, list.RowCount).Where(list.IsSelected)];

    [AvaloniaFact]
    public async Task Rows_show_title_artist_and_time_and_a_file_without_tags_its_name()
    {
        var tracks = await AddAsync("One", "Two");
        var window = ShowWindow();
        var panel = PanelOf(window);
        Assert.Equal("Playing Tracks", HeaderOf(window));
        Assert.Empty(panel.Entries);

        await _nowPlaying.PlayNowAsync(tracks, 0);
        WaitForTitles(panel, "One", "Two");
        var text = panel.Texts!.Of(panel.Entries[1]);
        Assert.Equal("Artist of Two", text.Artist);
        Assert.Matches(@"^0:0\d$", text.Time);

        await _viewModel.OpenCommand.ExecuteAsync(TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 10 * 48000));
        UiWaitUntil(() => panel.Entries.Count == 1 && panel.Texts.Of(panel.Entries[0]) is { Title: "tone.wav", Time: "0:10" }, "the file shows");
        window.Close();
    }

    [AvaloniaFact]
    public async Task Only_the_playing_entry_has_the_speaker_and_the_indent_not_the_same_track_elsewhere()
    {
        var tracks = await AddAsync("One");
        var window = ShowWindow();
        var panel = PanelOf(window);
        await _nowPlaying.PlayNowAsync([tracks[0], tracks[0], tracks[0]], 1);
        WaitUntilPlays(panel, 1);
        WaitForTitles(panel, "One", "One", "One");
        Assert.Empty(SelectedIn(panel));

        // How far from the row's left edge the first pixels of its artist line are; the speaker is on the title's.
        double Indent(int row)
        {
            var frame = RenderedFrame.Capture(window);
            var rect = RectOf(panel, row);
            var artist = new Rect(rect.X, rect.Center.Y, rect.Width, (rect.Height / 2) - 1);
            return frame.Where(artist, c => !RenderedFrame.Near(Token("K.PanelListBg"), c, 24)).Min(p => p.X) - rect.X;
        }

        Assert.Equal(Indent(0), Indent(2));
        Assert.True(Indent(1) >= Indent(0) + 8, $"{Indent(1)} against {Indent(0)}");

        _nowPlaying.Next();
        WaitUntilPlays(panel, 2);
        Assert.Equal(Indent(0), Indent(1));
        Assert.True(Indent(2) >= Indent(0) + 8, $"{Indent(2)} against {Indent(0)}");
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_skipped_entry_has_a_box_with_a_dash_unless_it_plays()
    {
        var tracks = await AddAsync("One");
        var window = ShowWindow();
        var panel = PanelOf(window);
        await _nowPlaying.PlayNowAsync([tracks[0], tracks[0], tracks[0]], 0);
        WaitUntilPlays(panel, 0);
        WaitForTitles(panel, "One", "One", "One");
        var speaker = MarkOf(0);

        _nowPlaying.ToggleSkip([panel.Entries[0].Id, panel.Entries[1].Id]);
        UiWaitUntil(() => panel.Skipped!.Count == 2, "they are skipped");

        Assert.Equal(speaker, MarkOf(0));
        var skipped = MarkOf(1);
        Assert.NotEqual(speaker, skipped);
        Assert.NotEqual(MarkOf(2), skipped);
        Assert.Equal(Left(MarkOf(0), 1), Left(skipped, 1)); // both lines are indented as for the speaker
        Assert.True(Left(skipped, 1) >= Left(MarkOf(2), 1) + 8);

        _nowPlaying.ToggleSkip([panel.Entries[1].Id]);
        UiWaitUntil(() => panel.Skipped!.Count == 1, "one is not any more");
        Assert.Equal(MarkOf(2), MarkOf(1));
        window.Close();

        // The pixels drawn at the left of a row, from its corner; its lower half is the artist line.
        HashSet<(double X, double Y)> MarkOf(int row)
        {
            RenderFrames();
            var rect = RectOf(panel, row);
            return [.. RenderedFrame.Capture(window).Where(new Rect(rect.X, rect.Y, 40, rect.Height - 1), c => !RenderedFrame.Near(Token("K.PanelListBg"), c, 24)).Select(p => (p.X - rect.X, p.Y - rect.Y))];
        }

        double Left(HashSet<(double X, double Y)> pixels, int line) => pixels.Where(p => p.Y >= line * panel.RowHeight / 2).Min(p => p.X);
    }

    [AvaloniaFact]
    public async Task The_selected_entries_are_skipped_by_hotkey()
    {
        var tracks = await AddAsync("One", "Two");
        _settings.Set(HotkeySettings.Keys, [new StoredHotkey("PlaybackToggleSkip", "F9", false)]);
        var window = ShowWindow();
        var panel = PanelOf(window);
        await _nowPlaying.PlayNowAsync(tracks, 0);
        WaitForTitles(panel, "One", "Two");
        Click(panel, 1);

        Press(window, Key.F9, PhysicalKey.F9);

        UiWaitUntil(() => panel.Skipped!.SetEquals([panel.Entries[1].Id]), "it is skipped");
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_selected_row_fills_with_the_highlight_and_its_artist_is_paler()
    {
        var tracks = await AddAsync("One", "Two");
        var window = ShowWindow();
        var panel = PanelOf(window);
        await _nowPlaying.PlayNowAsync(tracks, 0);
        WaitForTitles(panel, "One", "Two");

        Click(panel, 1);

        Assert.Equal([1], SelectedIn(panel));
        var frame = RenderedFrame.Capture(window);
        var rect = RectOf(panel, 1);
        Assert.Equal(Token("K.PanelListSelectionBg"), frame.At(new Point(rect.Center.X, rect.Y + 1)));
        int Darkest(double y) => frame.Where(new Rect(rect.X, y, rect.Width, rect.Height / 2), _ => true).Min(p => frame[p.X, p.Y].G);
        Assert.True(Darkest(rect.Y) < 80);
        Assert.InRange(Darkest(rect.Center.Y), 0.55 * Token("K.PanelListSelectionBg").G, 0.8 * Token("K.PanelListSelectionBg").G); // 40 % of black over it
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_double_click_or_enter_plays_the_entry_and_the_keys_move()
    {
        var tracks = await AddAsync("One", "Two", "Three", "Four");
        var window = ShowWindow();
        var panel = PanelOf(window);
        await _nowPlaying.PlayNowAsync([.. tracks, tracks[0]], 0);
        WaitUntilPlays(panel, 0);

        Click(panel, 2, times: 2);
        WaitUntilPlays(panel, 2);

        Press(window, Key.End, PhysicalKey.End);
        Assert.Equal([4], SelectedIn(panel));
        Press(window, Key.Enter, PhysicalKey.Enter);
        WaitUntilPlays(panel, 4); // the Track of row 0 too

        Press(window, Key.Home, PhysicalKey.Home);
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Press(window, Key.Up, PhysicalKey.ArrowUp);
        Assert.Equal([1], SelectedIn(panel));
        Press(window, Key.Enter, PhysicalKey.Enter);
        WaitUntilPlays(panel, 1);
        Assert.Equal(5, panel.Entries.Count);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Going_to_the_playing_track_scrolls_the_panel_to_it()
    {
        var tracks = await AddAsync("One");
        var window = ShowWindow();
        var panel = PanelOf(window);
        await _nowPlaying.PlayNowAsync([.. Enumerable.Repeat(tracks[0], 300)], 200);
        WaitUntilPlays(panel, 200);
        Assert.Equal(0, panel.VerticalOffset);

        await window.Commands.RunAsync("GeneralGotoNowPlayingTrack");
        Dispatcher.UIThread.RunJobs();

        Assert.True(new Rect(panel.Bounds.Size).Contains(panel.RowBounds(200)));
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_upcoming_view_starts_with_the_playing_entry_and_the_queued_and_is_remembered()
    {
        var tracks = await AddAsync("One", "Two", "Three", "Four");
        _settings.Set(HeaderBarSettings.Buttons, [new HeaderButton("ViewToggleShowUpcomingTracks", "Upcoming", "All")]);
        var window = ShowWindow();
        string? Caption() => window.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("headerButton")).Content as string;
        var panel = PanelOf(window);
        await _nowPlaying.PlayNowAsync(tracks, 1);
        await _nowPlaying.QueueNextAsync([tracks[0]]);
        string[] all = [.. _nowPlaying.Current.Entries.Select(entry => Path.GetFileNameWithoutExtension(entry.Path))];
        WaitForTitles(panel, all);
        Assert.Equal("Upcoming", Caption());

        await window.Commands.RunAsync("ViewToggleShowUpcomingTracks");
        WaitForTitles(panel, all[1..]);
        Assert.Equal("Upcoming Tracks", HeaderOf(window));
        Assert.Equal("All", Caption());

        _nowPlaying.Next();
        WaitForTitles(panel, all[2..]);
        WaitUntilPlays(panel, 0);
        window.Close();

        using (var again = new MainWindowViewModel(_nowPlaying, _library, _settings)) Assert.True(again.PlayingTracks.ShowsUpcoming);
    }

    [AvaloniaFact]
    public async Task The_upcoming_view_has_at_most_100_rows()
    {
        var tracks = await AddAsync("One");
        await _nowPlaying.PlayNowAsync([.. Enumerable.Repeat(tracks[0], 300)], 0);
        _viewModel.PlayingTracks.ToggleShowsUpcoming();

        UiWaitUntil(() => _viewModel.PlayingTracks.Entries.Count == 100, "100 rows");
        Assert.Equal(_nowPlaying.Current.Entries.Take(100), _viewModel.PlayingTracks.Entries);
    }

    [AvaloniaFact]
    public async Task The_upcoming_view_follows_the_shuffled_order()
    {
        var tracks = await AddAsync("One", "Two", "Three", "Four", "Five", "Six");
        await _nowPlaying.PlayNowAsync(tracks, 0);
        _viewModel.PlayingTracks.ToggleShowsUpcoming();
        _nowPlaying.SetShuffle(true);
        await _nowPlaying.QueueLastAsync([]); // it is in effect
        var shuffled = _nowPlaying.Current;
        Assert.True(shuffled.IsShuffled);

        UiWaitUntil(() => _viewModel.PlayingTracks.Entries.Skip(1).SequenceEqual(shuffled.Upcoming), "the shuffled order shows");
        var second = _viewModel.PlayingTracks.Entries[1];
        _nowPlaying.Next();
        UiWaitUntil(() => _viewModel.PlayingTracks.PlayingEntry == second.Id, "what was shown next plays");

        // Another mode orders what is left again. By artist, each of these Tracks is by another.
        foreach (var mode in new[] { ShuffleMode.HigherRated, ShuffleMode.RecentlyAdded, ShuffleMode.Artist })
        {
            var before = _nowPlaying.Current.Upcoming;
            _settings.Set(NowPlayingSettings.ShuffleMode, mode);
            await _nowPlaying.QueueLastAsync([]); // the mode is in effect
            var now = _nowPlaying.Current.Upcoming;
            Assert.Equal(before.Select(entry => entry.Id.Value).Order(), now.Select(entry => entry.Id.Value).Order());
            UiWaitUntil(() => _viewModel.PlayingTracks.Entries.Skip(1).SequenceEqual(now), $"the order of {mode} shows");
        }
    }

    [AvaloniaFact]
    public async Task The_panels_menu_checks_show_upcoming_tracks_and_opens_by_key_too()
    {
        var tracks = await AddAsync("One", "Two");
        var window = ShowWindow();
        var panel = PanelOf(window);
        await _nowPlaying.PlayNowAsync(tracks, 0);
        WaitForTitles(panel, "One", "Two");
        MenuItem[] Shown() => [.. window.GetVisualDescendants().OfType<ContextMenu>().Where(m => m != window.ContextMenu).SelectMany(m => m.Items.OfType<MenuItem>())];
        void CloseMenu()
        {
            foreach (var menu in window.GetVisualDescendants().OfType<ContextMenu>().ToList()) menu.Close();
            Dispatcher.UIThread.RunJobs();
        }

        Click(panel, 1, button: MouseButton.Right);
        var item = Shown().Single(i => (string?)i.Header == "Show Upcoming Tracks");
        Assert.False(item.IsChecked);
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        CloseMenu();
        Assert.True(_viewModel.PlayingTracks.ShowsUpcoming);

        window.KeyPress(Key.Apps, RawInputModifiers.None, PhysicalKey.ContextMenu, null);
        window.KeyRelease(Key.Apps, RawInputModifiers.None, PhysicalKey.ContextMenu, null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(Shown().Single(i => (string?)i.Header == "Show Upcoming Tracks").IsChecked);
        CloseMenu();
        window.Close();
    }

    [AvaloniaFact]
    public async Task Changed_tags_show_and_a_track_that_left_the_library_stays_by_its_path()
    {
        var tracks = await AddAsync("One", "Playing", "Two");
        var window = ShowWindow();
        var panel = PanelOf(window);
        await _nowPlaying.PlayNowAsync(tracks, 1); // the playing file is in use
        WaitForTitles(panel, "One", "Playing", "Two");
        var gone = panel.Entries[2];

        using (var database = new SqliteConnection($"Data Source={Path.Combine(_library.Folder, SqliteLibrary.DatabaseFileName)}"))
        {
            database.Open();
            using var delete = database.CreateCommand();
            delete.CommandText = $"DELETE FROM track WHERE id = {gone.Track!.Value.Value}";
            Assert.Equal(1, delete.ExecuteNonQuery());
        }

        // A new file with other tags in the first one's place, and the second not found again by the scan.
        File.Move(gone.Path, Path.Combine(_folder, "Two.mp3"));
        File.Delete(Path.Combine(_music, "One.mp3"));
        TaggedMedia.Mp3(_music, "One.mp3", new TestTags(Title: "Uno, a longer title", Artist: "Artist"));
        await _library.ScanAsync([_music], TestContext.Current.CancellationToken);

        WaitForTitles(panel, "Uno, a longer title", "Playing", "Two.mp3");
        Assert.Equal(gone.Id, panel.Entries[2].Id);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_playing_row_can_be_selected_or_coloured_in_each_list_on_its_own()
    {
        var tracks = await AddAsync("Four", "One", "Three", "Two");
        var window = ShowWindow();
        var (panel, list) = (PanelOf(window), TracksOf(window));
        await _nowPlaying.PlayNowAsync(tracks, 0);
        WaitUntilPlays(panel, 0);
        Assert.Empty(SelectedIn(panel));
        Assert.Empty(SelectedIn(list));

        _settings.Set(NowPlayingSettings.HighlightInPlayingTracks, PlayingHighlight.SelectRow);
        UiWaitUntil(() => SelectedIn(panel) is [0], "the panel selects the playing row");
        _nowPlaying.Next();
        UiWaitUntil(() => SelectedIn(panel) is [1], "it selects the new one");
        Assert.Empty(SelectedIn(list));

        _settings.Set(NowPlayingSettings.HighlightInPlayingTracks, PlayingHighlight.None);
        _settings.Set(NowPlayingSettings.HighlightInMainPanel, PlayingHighlight.SelectRow);
        _nowPlaying.Next();
        UiWaitUntil(() => SelectedIn(list) is [2], "the track list selects the playing row");
        Assert.Equal([1], SelectedIn(panel));

        Click(list, 0);
        Click(panel, 0);
        bool IsColoured(RowsView rows, int row)
        {
            var (colour, frame) = (Token("K.PlayingFg"), RenderedFrame.Capture(window));
            return frame.Where(RectOf(rows, row), c => RenderedFrame.Near(colour, c, 24)).Any();
        }

        Assert.False(IsColoured(panel, 2));
        Assert.False(IsColoured(list, 2));
        _settings.Set(NowPlayingSettings.HighlightInPlayingTracks, PlayingHighlight.ColourText);
        UiWaitUntil(() => IsColoured(panel, 2), "the panel colours the playing row's text");
        Assert.False(IsColoured(panel, 1));
        Assert.False(IsColoured(list, 2));
        _settings.Set(NowPlayingSettings.HighlightInMainPanel, PlayingHighlight.ColourText);
        UiWaitUntil(() => IsColoured(list, 2), "the track list colours it too");
        window.Close();
    }

    [AvaloniaFact]
    public async Task Playback_follows_the_cursor_when_asked_until_the_panel_is_clicked()
    {
        var tracks = await AddAsync("One", "Two", "Three", "Four", "Five");
        var window = ShowWindow();
        var (panel, list) = (PanelOf(window), TracksOf(window));
        await _nowPlaying.PlayNowAsync(tracks, 0);
        WaitUntilPlays(panel, 0);

        Click(list, 2); // another row than below: two quick clicks on one row are a double-click
        _nowPlaying.Next();
        WaitUntilPlays(panel, 1); // it is off

        _settings.Set(NowPlayingSettings.FollowCursor, true);
        Click(list, 3);
        _nowPlaying.Next();
        WaitUntilPlays(panel, 3);

        Click(list, 0);
        Click(panel, 1);
        _nowPlaying.Next();
        WaitUntilPlays(panel, 4);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Keeping_the_last_10_played_shows_10_rows_before_the_playing_one_after_15_tracks()
    {
        var tracks = await AddAsync("One");
        _settings.Set(NowPlayingSettings.KeepPlayed, 10);
        await _nowPlaying.PlayNowAsync([.. Enumerable.Repeat(tracks[0], 20)], 0);
        for (var i = 0; i < 15; i++) _nowPlaying.Next();

        UiWaitUntil(() => _viewModel.PlayingTracks.Entries.Count == 15 && _viewModel.PlayingTracks.PlayingEntry == _viewModel.PlayingTracks.Entries[10].Id, "10 played rows are left");

        _settings.Set(NowPlayingSettings.KeepPlayed, 2);
        UiWaitUntil(() => _viewModel.PlayingTracks.Entries.Count == 7, "2 are left at once");
    }

    [AvaloniaFact]
    public void Dragging_the_splitter_sizes_the_column_which_is_remembered_and_leaves_the_tracks_room()
    {
        var window = ShowWindow();
        double Width() => PanelOf(window).Bounds.Width;
        Assert.Equal(250, Width());

        var splitter = window.GetVisualDescendants().OfType<GridSplitter>().Single();
        var from = splitter.TranslatePoint(new Point(splitter.Bounds.Width / 2, 200), window)!.Value;
        window.MouseDown(from, MouseButton.Left);
        window.MouseMove(from - new Point(100, 0));
        window.MouseUp(from - new Point(100, 0), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(350, Width());
        Assert.Equal(350, _settings.Get(UiStateSettings.PlayingTracksWidth));
        window.Close();

        window = ShowWindow();
        Assert.Equal(350, Width());
        window.Width = 500;
        Dispatcher.UIThread.RunJobs();
        Assert.True(TracksOf(window).Bounds.Width >= 199, $"{TracksOf(window).Bounds.Width}");
        window.Close();
        Assert.Equal(350, _settings.Get(UiStateSettings.PlayingTracksWidth));
    }

    [AvaloniaFact]
    public async Task A_list_of_100_000_draws_and_reads_only_what_comes_into_view()
    {
        var tracks = await AddAsync([.. Enumerable.Range(0, 400).Select(i => $"Title {i:000}")]);
        var window = ShowWindow();
        var panel = PanelOf(window);
        await _nowPlaying.PlayNowAsync([.. Enumerable.Range(0, 100_000).Select(i => tracks[i % tracks.Count])], 0);
        UiWaitUntil(() => panel.Entries.Count == 100_000 && panel.Texts!.Of(panel.Entries[0]).Title == "Title 000", "the list shows");
        RenderFrames();
        var inView = (int)(panel.Bounds.Height / panel.RowHeight) + 2;
        _counted.Batches.Clear();

        var before = panel.RowsDrawn;
        Click(panel, 0); // the keys go to the panel
        Press(window, Key.End, PhysicalKey.End);
        UiWaitUntil(() => panel.Texts!.Of(panel.Entries[^1]).Title == "Title 399", "the last rows' texts are read");
        RenderFrames();

        Assert.InRange(panel.RowsDrawn - before, 1, 4 * inView);
        Assert.InRange(_counted.Batches.Count, 1, 2);
        Assert.All(_counted.Batches, count => Assert.InRange(count, 1, 200));

        // Playing on redraws two rows and reads nothing.
        Click(panel, 99_998, times: 2);
        WaitUntilPlays(panel, 99_998);
        RenderFrames();
        _counted.Batches.Clear();
        before = panel.RowsDrawn;
        _nowPlaying.Next();
        WaitUntilPlays(panel, 99_999);
        RenderFrames();
        Assert.InRange(panel.RowsDrawn - before, 2, 4);
        Assert.Empty(_counted.Batches);
        window.Close();
    }
}
