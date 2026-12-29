using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Kitara.App.Controls.TrackList;
using Kitara.App.Theme;
using Kitara.Audio.Tests;
using Kitara.Playback;
using Kitara.Tags.Tests;

namespace Kitara.App.Tests.Features;

/// <summary>
/// The track list's look and interaction, headless over a real
/// <b>Library</b> and the real Player: auto-fit widths, alignment, click and key selection, Enter,
/// focus moves, hover, theme colours, rating stars and the playing marker.
/// </summary>
public sealed class TrackListInteractionTests : MainWindowTestBase
{
    private static Color Token(string key) => KitaraLight.Tokens.Single(t => t.Key == key).Color;

    private static TrackListView ListOf(Window window) =>
        Part<TrackListView>(window, "TrackList");

    private async Task<TrackListView> AddAsync(Window window, int count)
    {
        var list = ListOf(window);
        await AddMusicAsync(count);
        return list;
    }

    private Task<TrackListView> ShowMp3sAsync(Window window, int count)
    {
        for (var i = 0; i < count; i++)
        {
            TaggedMedia.Mp3(_music, $"{i:000}.mp3", new TestTags(Title: $"Title {i:000}", Artist: "Artist", Album: "Album", TrackNo: (uint)(i + 1)));
        }

        return AddAsync(window, count);
    }

    private static int ColumnOf(TrackListView list, string header) =>
        list.Columns!.Select((c, i) => (c, i)).Single(x => x.c.Header == header).i;

    private static double ColumnLeft(TrackListView list, int column) => list.ColumnWidths.Take(column).Sum();

    /// <summary>A cell's rectangle in window coordinates.</summary>
    private static Rect CellRect(Window window, TrackListView list, int row, int column)
    {
        var bounds = list.RowBounds(row);
        var topLeft = list.TranslatePoint(new Point(bounds.X + ColumnLeft(list, column), bounds.Y), window)!.Value;
        return new Rect(topLeft, new Size(list.ColumnWidths[column], bounds.Height));
    }

    /// <summary>A point in the row's blank Genre cell (no track here has a genre).</summary>
    private static Point BlankOf(Window window, TrackListView list, int row) => CellRect(window, list, row, ColumnOf(list, "Genre")).Center;

    private static int[] Selected(TrackListView list) => [.. Enumerable.Range(0, list.Rows!.Count).Where(list.IsSelected)];

    // Auto-fit over the factory total: the columns with a minimum or maximum (Status and
    // Rating fixed, Time with a minimum) scale with the panel and are clamped; the free columns
    // share the rest in their factory proportions.
    [AvaloniaTheory]
    [InlineData(800, 1.0)]
    [InlineData(1000, 1.0)]
    [InlineData(1400, 1.0)]
    [InlineData(800, 1.5)]
    [InlineData(1000, 1.5)]
    [InlineData(1400, 1.5)]
    public void Columns_fit_the_panel_with_time_scaled_with_it_and_rating_fixed(double windowWidth, double scale)
    {
        var window = ShowWindow(width: windowWidth, height: 600);
        window.SetRenderScaling(scale);
        Dispatcher.UIThread.RunJobs();
        var list = ListOf(window);
        var widths = list.ColumnWidths;
        var panel = list.RowBounds(0).Width;
        var pixel = 1 / scale;
        var factory = TrackListColumn.MusicFactory;
        var factor = panel / factory.Sum(c => c.Width);
        var freeTotal = factory.Where(c => !c.IsClamped).Sum(c => c.Width);
        var artist = ColumnOf(list, "Artist");
        var title = ColumnOf(list, "Title");

        Assert.Equal(panel, widths.Sum(), pixel);
        double clamped = 0;
        for (var c = 0; c < factory.Count; c++)
        {
            if (!factory[c].IsClamped) continue;
            var expected = Math.Clamp(factory[c].Width * factor, factory[c].MinWidth ?? 0, factory[c].MaxWidth ?? double.MaxValue);
            Assert.Equal(expected, widths[c], pixel);
            clamped += widths[c];
        }

        // The free columns keep the factory proportions (Title : Artist), to a device pixel each.
        Assert.Equal(factory[title].Width / factory[artist].Width, widths[title] / widths[artist], 2 * pixel / widths[artist]);
        Assert.Equal(factory[artist].Width * (panel - clamped) / freeTotal, widths[artist], pixel);
        Assert.All(widths, w => Assert.Equal(Math.Round(w * scale), w * scale, 6));
        window.Close();
    }

    [AvaloniaFact]
    public void Time_grows_on_a_wide_panel_and_stops_at_its_minimum_on_a_narrow_one()
    {
        var window = ShowWindow(width: 1400, height: 600);
        var list = ListOf(window);
        var time = ColumnOf(list, "Time");
        var rating = ColumnOf(list, "Rating");
        Assert.True(list.ColumnWidths[time] > TrackListColumn.MusicFactory[time].Width);

        // The main window is at least 640 wide, so narrow the list itself (a panel of 400 is a factor
        // of 0.57: Time would be 25.9 and Status 9.2).
        list.Width = 400;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(TrackListColumn.MusicFactory[time].MinWidth, list.ColumnWidths[time]);
        Assert.Equal(TrackListColumn.MusicFactory[0].Width, list.ColumnWidths[0]);
        Assert.Equal(TrackListColumn.MusicFactory[rating].Width, list.ColumnWidths[rating]);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Time_is_drawn_right_aligned_and_title_left_aligned()
    {
        var window = ShowWindow();
        var list = await ShowMp3sAsync(window, 2);
        var frame = RenderedFrame.Capture(window);
        static bool Dark(Color c) => c.R < 128;

        var time = CellRect(window, list, 0, ColumnOf(list, "Time"));
        var timeInk = frame.Where(time, Dark).Select(p => p.X).ToList();
        Assert.NotEmpty(timeInk);
        Assert.InRange(time.Right - list.CellPadding - timeInk.Max(), 0, 2);
        Assert.True(timeInk.Min() > time.Left + list.CellPadding + 4, "the time text does not start at the left of its cell");

        var title = CellRect(window, list, 0, ColumnOf(list, "Title"));
        var titleInk = frame.Where(title, Dark).Select(p => p.X).ToList();
        Assert.InRange(titleInk.Min() - (title.Left + list.CellPadding), -1, 2);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Click_ctrl_or_cmd_click_and_shift_click_select_tracks()
    {
        var window = ShowWindow();
        var list = await ShowMp3sAsync(window, 10);

        Click(window, BlankOf(window, list, 2));
        Assert.Equal([2], Selected(list));
        Click(window, BlankOf(window, list, 5), modifiers: Command);
        Assert.Equal([2, 5], Selected(list));
        Click(window, BlankOf(window, list, 7), modifiers: RawInputModifiers.Shift);
        Assert.Equal([5, 6, 7], Selected(list)); // from the anchor (the last plain or Ctrl/Cmd click)
        Click(window, BlankOf(window, list, 6), modifiers: Command);
        Assert.Equal([5, 7], Selected(list));
        Click(window, BlankOf(window, list, 9), modifiers: Command | RawInputModifiers.Shift);
        Assert.Equal([5, 6, 7, 8, 9], Selected(list)); // Ctrl/Cmd+Shift adds the range from 6
        Click(window, BlankOf(window, list, 0));
        Assert.Equal([0], Selected(list));
        Assert.Equal(PlayerState.NoFile, _player.Current.State);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Keys_move_the_focus_and_the_selection_at_once()
    {
        var wake = new CountingWake();
        var window = ShowWindow(wake: wake);
        var list = await ShowMp3sAsync(window, 150);
        var page = (int)((list.Bounds.Height - list.RowHeight) / list.RowHeight) - 1;
        Click(window, BlankOf(window, list, 0));

        // Each key applies at once (no queued jump): checked straight after the key, before any queued work runs.
        SendKeyDown(window, Key.Down);
        AssertFocus(list, 1, 1);
        SendKeyDown(window, Key.Down, RawInputModifiers.Shift);
        SendKeyDown(window, Key.Down, RawInputModifiers.Shift);
        AssertFocus(list, 3, 1, 2, 3);
        SendKeyDown(window, Key.Down, Command);
        AssertFocus(list, 4, 1, 2, 3); // Ctrl/Cmd moves the focus alone

        for (var i = 1; i <= 3; i++)
        {
            SendKeyDown(window, Key.PageDown);
            AssertFocus(list, 4 + (i * page), 4 + (i * page));
            AssertShown(list, list.FocusedRow);
        }

        SendKeyDown(window, Key.End);
        AssertFocus(list, 149, 149);
        AssertShown(list, 149);
        SendKeyDown(window, Key.PageUp);
        Assert.Equal(149 - page, list.FocusedRow);
        SendKeyDown(window, Key.Up);
        Assert.Equal(148 - page, list.FocusedRow);
        SendKeyDown(window, Key.Home);
        AssertFocus(list, 0, 0);
        Assert.Equal(0, list.VerticalOffset);
        SendKeyDown(window, Key.Up);
        Assert.Equal(0, list.FocusedRow);

        Assert.Equal(12, wake.Pokes); // every key move wakes the timer
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, list.FocusedRow); // nothing was left queued
        window.Close();
    }

    /// <summary>
    /// Sends a key-down and runs no queued work. The headless <c>KeyPress</c> runs it before it returns,
    /// so with that a move that is only queued would look like one made at once.
    /// </summary>
    private static void SendKeyDown(Window window, Key key, RawInputModifiers modifiers = RawInputModifiers.None) =>
        ((InputElement)window.FocusManager!.GetFocusedElement()!).RaiseEvent(
            new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = (KeyModifiers)modifiers });

    private static void AssertFocus(TrackListView list, int focused, params int[] selected)
    {
        Assert.Equal(focused, list.FocusedRow);
        Assert.Equal(selected, Selected(list));
    }

    private static void AssertShown(TrackListView list, int row)
    {
        var bounds = list.RowBounds(row);
        Assert.True(bounds.Top >= list.RowHeight - 0.01 && bounds.Bottom <= list.Bounds.Height + 0.01, $"row {row} is in view ({bounds})");
    }

    [AvaloniaFact]
    public async Task Enter_plays_the_focused_track()
    {
        var window = ShowWindow();
        var list = await ShowMp3sAsync(window, 3);
        Click(window, BlankOf(window, list, 0));
        Press(window, Key.Down);

        Press(window, Key.Enter);

        UiWaitUntil(() => _player.Current.State == PlayerState.Playing, "the focused track plays");
        Assert.Equal(Path.Combine(_music, "001.mp3"), _player.Current.Path);
        UiWaitUntil(() => _nowPlaying.Current.Entries.Count == 3, "the Now Playing list holds the whole view");
        UiWaitUntil(() => _capture.Drain(new float[4800 * 2]) > 0, "the output receives the track's audio");
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_programmatic_focus_move_keeps_the_selection()
    {
        var window = ShowWindow();
        var list = await ShowMp3sAsync(window, 10);
        Click(window, BlankOf(window, list, 1));
        Click(window, BlankOf(window, list, 3), modifiers: Command);

        list.MoveFocus(6);
        AssertFocus(list, 6, 1, 3);

        window.FocusManager!.Focus(null);
        Dispatcher.UIThread.RunJobs();
        Assert.False(list.IsFocused);
        list.Focus();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal([1, 3], Selected(list));

        Press(window, Key.Down, Command);
        AssertFocus(list, 7, 1, 3);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Hover_colours_only_unselected_rows_in_the_theme_colours()
    {
        var window = ShowWindow();
        var list = await ShowMp3sAsync(window, 6);
        var hover = Token("K.ListHoverBg");
        var selectionColour = Token("K.ListSelectionBg");
        Assert.Equal(Color.Parse("#E8E8E8"), hover);
        Assert.Equal(Color.Parse("#F5ECAC"), selectionColour);

        window.MouseMove(BlankOf(window, list, 2));
        Assert.True(RenderedFrame.Near(hover, RenderedFrame.Capture(window).At(BlankOf(window, list, 2))), "an unselected row takes the hover colour");

        window.MouseMove(BlankOf(window, list, 4));
        var frame = RenderedFrame.Capture(window);
        Assert.True(RenderedFrame.Near(Token("K.ListBg"), frame.At(BlankOf(window, list, 2))), "the row left resets to its own colour");
        Assert.True(RenderedFrame.Near(hover, frame.At(BlankOf(window, list, 4))));

        Click(window, BlankOf(window, list, 3));
        window.MouseMove(BlankOf(window, list, 3));
        Assert.True(RenderedFrame.Near(selectionColour, RenderedFrame.Capture(window).At(BlankOf(window, list, 3))), "hover does not recolour a selected row");

        window.MouseMove(BlankOf(window, list, 5));
        frame = RenderedFrame.Capture(window);
        Assert.True(RenderedFrame.Near(selectionColour, frame.At(BlankOf(window, list, 3))), "leaving a selected row keeps the selection colour");
        Assert.True(RenderedFrame.Near(hover, frame.At(BlankOf(window, list, 5))));

        // Not the Fluent accent colour.
        if (Application.Current!.TryGetResource("SystemAccentColor", null, out var accent) && accent is Color fluent)
        {
            Assert.False(RenderedFrame.Near(fluent, frame.At(BlankOf(window, list, 3)), 16));
        }

        window.MouseMove(new Point(4, window.Bounds.Height - 4)); // the player bar
        Assert.True(RenderedFrame.Near(Token("K.ListAltBg"), RenderedFrame.Capture(window).At(BlankOf(window, list, 5))), "leaving the list resets the hover");
        window.Close();
    }

    [AvaloniaFact]
    public async Task Rating_cells_show_half_stars_from_the_stored_rating_and_a_star_click_does_nothing()
    {
        // Artists sort the rows: A unrated, B 0, C half a star, D two and a half, E five stars.
        var ratings = new (string Artist, string? Rating)[] { ("A", null), ("B", "0"), ("C", "10"), ("D", "50"), ("E", "100") };
        foreach (var (artist, stored) in ratings)
        {
            var path = TaggedMedia.Flac(_music, $"{artist}.flac", new TestTags(Title: "T", Artist: artist));
            if (stored is not null) TaggedMedia.Edit(path, file => file.Tag<TagLib.Ogg.XiphComment>(TagLib.TagTypes.Xiph).SetField("RATING", stored));
        }

        var window = ShowWindow();
        var list = await AddAsync(window, 5);
        var frame = RenderedFrame.Capture(window);
        var rating = ColumnOf(list, "Rating");
        var star = Token("K.ListStar");
        var empty = Token("K.ListStarEmpty");
        var filled = new int[5];
        var unfilled = new int[5];
        for (var row = 0; row < 5; row++)
        {
            var cell = CellRect(window, list, row, rating);
            filled[row] = frame.Where(cell, c => RenderedFrame.Near(star, c, 24)).Count();
            unfilled[row] = frame.Where(cell, c => RenderedFrame.Near(empty, c, 24)).Count();
        }

        Assert.Equal((0, 0), (filled[0], unfilled[0])); // unrated: no stars
        Assert.Equal(0, filled[1]);
        Assert.True(unfilled[1] > 0, "a 0 rating shows five empty stars");
        Assert.True(filled[2] > 0 && filled[2] * 3 < filled[3], $"half a star ({filled[2]}) is a fifth of two and a half ({filled[3]})");
        Assert.InRange(filled[3] * 2.0 / filled[4], 0.85, 1.15);
        Assert.True(unfilled[4] * 4 < unfilled[1], $"five stars leave no empty star ({unfilled[4]} edge pixels against {unfilled[1]})");

        Click(window, BlankOf(window, list, 0));
        var onStar = CellRect(window, list, 3, rating);
        var point = new Point(onStar.Left + list.CellPadding + 3, onStar.Center.Y);
        Click(window, point);
        AssertFocus(list, 0, 0);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_playing_marker_follows_the_playing_track_and_clears_on_stop()
    {
        var window = ShowWindow();
        var list = await ShowMp3sAsync(window, 3);
        static bool Dark(Color c) => c.R < 128;
        int Marker(int row) => RenderedFrame.Capture(window).Where(CellRect(window, list, row, 0), Dark).Count();
        Assert.Equal(0, Marker(1));

        var point = BlankOf(window, list, 1);
        DoubleClick(window, point);
        UiWaitUntil(() => list.PlayingTrack == list.Rows!.TrackAt(1), "row 1 is marked playing");
        Assert.True(Marker(1) > 0, "the Status cell shows the marker");
        Assert.Equal(0, Marker(0));

        Press(window, Key.Down);
        Press(window, Key.Enter);
        UiWaitUntil(() => list.PlayingTrack == list.Rows!.TrackAt(2), "the marker moves to row 2");
        Assert.Equal(0, Marker(1));
        Assert.True(Marker(2) > 0);

        _viewModel.PlayerBar.StopCommand.Execute(null);
        UiWaitUntil(() => list.PlayingTrack is null, "stop clears the marker");
        Assert.Equal(0, Marker(2));
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_player_bar_and_the_marker_follow_the_list_to_the_next_track_and_to_a_file_outside_the_library()
    {
        var window = ShowWindow();
        var list = await ShowMp3sAsync(window, 3);
        await _nowPlaying.PlayNowAsync(_viewModel.TrackList.Rows.Tracks, 0);
        UiWaitUntil(() => list.PlayingTrack == list.Rows!.TrackAt(0), "row 0 is marked playing");

        var first = _player.Current.Path;
        UiWaitUntil(() =>
        {
            // No further than into the next: that one would end before the list shows it.
            while (_player.Current.Path == first && _capture.Drain(new float[4800 * 2]) > 0) { }
            return list.PlayingTrack == list.Rows!.TrackAt(1);
        }, "the marker moves on when the track ends");
        Assert.Equal("Artist - Title 001", _viewModel.PlayerBar.DisplayName);

        await window.Commands.RunAsync("PlaybackNextTrack");
        UiWaitUntil(() => list.PlayingTrack == list.Rows!.TrackAt(2), "the marker moves on with Next");
        Assert.Equal("Artist - Title 002", _viewModel.PlayerBar.DisplayName);

        await _viewModel.OpenCommand.ExecuteAsync(TaggedMedia.Mp3(_folder, "outside.mp3", new TestTags(Title: "Outside", Artist: "Someone")));
        UiWaitUntil(() => list.PlayingTrack is null, "no row plays");
        Assert.Equal("Someone - Outside", _viewModel.PlayerBar.DisplayName);
        window.Close();
    }

    [AvaloniaFact]
    public async Task At_a_join_the_marker_the_name_the_length_and_the_position_switch_together()
    {
        const int Rate = 48000;
        foreach (var (title, seconds) in new[] { ("One", 5), ("Two", 8) })
        {
            TaggedMedia.Edit(EncodedMedia.Write(Path.Combine(_music, title + ".flac"), "flac", "flac", Rate, seconds * Rate), file => file.Tag.Title = title);
        }

        var window = ShowWindow();
        var list = await AddAsync(window, 2);
        var bar = _viewModel.PlayerBar;
        var tracks = Enumerable.Range(0, 2).Select(list.Rows!.TrackAt).ToArray();
        await _nowPlaying.PlayNowAsync(tracks, 0);
        UiWaitUntil(() => list.PlayingTrack == tracks[0], "the first is marked playing");
        var (name, length) = (bar.DisplayName, bar.TotalText);
        var shown = new List<(string Name, string Length, string Elapsed)>();
        bar.PropertyChanged += (_, _) => shown.Add((bar.DisplayName, bar.TotalText, bar.ElapsedText));

        Assert.Equal(4 * Rate, Take(4 * Rate));
        UiWaitUntil(() => bar.ElapsedText == "0:04", "it is near its end");
        Assert.Equal((name, length, tracks[0]), (bar.DisplayName, bar.TotalText, list.PlayingTrack));
        UiWaitUntil(() => _player.Current.Path is { } path && Take(Rate / 100) > 0 && _player.Current.Path != _nowPlaying.Current.Entries[0].Path, "the next has started");

        UiWaitUntil(() => list.PlayingTrack == tracks[1], "the marker moves on");
        Assert.NotEqual((name, length), (bar.DisplayName, bar.TotalText));
        Assert.Equal(("0:00", PlayerState.Playing), (bar.ElapsedText, _nowPlaying.Current.State));
        Assert.True(bar.IsPlaying);
        Assert.DoesNotContain(shown, now => now.Name == name && now.Length == length && now.Elapsed == "0:00"); // it did not stop first
        window.Close();
    }

    /// <summary>Has the output play so many frames; returns how many it did.</summary>
    private int Take(int frames)
    {
        var taken = 0;
        SpinWait.SpinUntil(() => (taken += _capture.Drain(new float[Math.Min(4800, frames - taken) * 2])) == frames, TimeSpan.FromSeconds(10));
        return taken;
    }

    private sealed class CountingWake : IScrollWake
    {
        public int Pokes { get; private set; }

        public void Poke() => Pokes++;
    }
}
