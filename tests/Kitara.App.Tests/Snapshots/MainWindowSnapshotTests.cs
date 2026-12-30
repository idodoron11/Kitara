using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Kitara.App.Controls.TrackList;
using Kitara.App.Features.Equaliser;
using Kitara.App.Features.PlayingTracks;
using Kitara.App.Frame;
using Kitara.App.Theme;
using Kitara.Tags.Tests;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.Audio.Tests;
using Kitara.Audio;
using Kitara.Fields;
using Kitara.Library;
using Kitara.Platform;
using Kitara.Playback;

namespace Kitara.App.Tests.Snapshots;

/// <summary>
/// Headless snapshots of the main window at 1280x800, its open <b>Main menu</b> and <b>Quick menu</b>, the header bar with command
/// buttons, the button editor, the volume pop-up and the Preferences dialog (bundled Inter font), in Kitara Light and,
/// for the main window, the menu, the header bar and Preferences, in Kitara Dark, against Kitara's own
/// committed baselines, one set per OS (macOS's header bar has neither menu control). The main window
/// (empty and playing), the menu and Preferences are also drawn at render scaling 1.5, 2.0 and 2.5
/// (names ending <c>-150</c>, <c>-200</c>, <c>-250</c>), which shows they are drawn at the screen's
/// resolution rather than stretched. Each test checks all its images before failing. A mismatch or a
/// missing baseline writes the rendered image to <c>snapshots-actual/</c> in the test output folder,
/// which CI uploads when the tests fail; to accept it, copy it over the baseline in this folder.
/// </summary>
public sealed class MainWindowSnapshotTests : MainWindowTestBase
{
    /// <summary>The largest difference in any colour channel that any number of pixels may have.</summary>
    internal const int ChannelTolerance = 16;

    /// <summary>
    /// How many pixels may differ by more than <see cref="ChannelTolerance"/>, up to
    /// <see cref="StrayChannelTolerance"/>: each OS has one set of baselines, and its x64 and arm64
    /// builds draw a few edge pixels of rounded corners differently.
    /// </summary>
    internal const int StrayPixels = 16;

    /// <summary>The largest difference allowed in any colour channel of a stray pixel.</summary>
    internal const int StrayChannelTolerance = 48;

    /// <summary>The render scalings above 1 that the main views are also drawn at.</summary>
    private static readonly double[] HigherScalings = [1.5, 2.0, 2.5];

    private readonly List<string> _mismatches = [];

    private static string OsName => Host.Os switch
    {
        HostOs.Windows => "windows",
        HostOs.MacOS => "macos",
        _ => "linux",
    };

    private static string BaselineFolder([CallerFilePath] string thisFile = "") => Path.GetDirectoryName(thisFile)!;

    [AvaloniaFact]
    public void The_empty_main_window_matches_its_baseline()
    {
        var window = ShowWindow();
        CheckAtEveryScaling(window, "main-window-empty");
        window.Close();
        AssertAllMatched();
    }

    [AvaloniaFact]
    public async Task The_main_window_with_a_file_playing_matches_its_baseline()
    {
        var window = ShowWindow();
        await _viewModel.OpenCommand.ExecuteAsync(TestMedia.WriteToneWav(_folder, "Some Song.wav", 48000, 10 * 48000));
        UiWaitUntil(() => _viewModel.PlayerBar.IsPlaying, "playing");
        // The capture output consumes nothing unless drained, so the position stays where the seek puts it.
        _viewModel.PlayerBar.SeekCommand.Execute(0.4);
        var time = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "TimeText");
        UiWaitUntil(() => time.Text == "0:04 / 0:10", "the time shows 0:04");

        CheckAtEveryScaling(window, "main-window-playing");
        window.Close();
        AssertAllMatched();
    }

    [AvaloniaFact]
    public async Task The_filled_track_list_matches_its_baseline()
    {
        var window = ShowWindow();
        await FillAsync(window);
        Check(window, "track-list-filled");
        window.Close();
        AssertAllMatched();
    }

    [AvaloniaFact]
    public async Task The_track_list_with_a_selection_matches_its_baseline()
    {
        var window = ShowWindow();
        var list = await FillAsync(window);
        foreach (var (row, modifiers) in new[] { (1, RawInputModifiers.None), (3, Command) })
        {
            // Near the right edge of the Album column.
            var bounds = list.RowBounds(row);
            var point = list.TranslatePoint(new Point(list.ColumnWidths.Take(4).Sum() - 6, bounds.Center.Y), window)!.Value;
            Click(window, point, modifiers: modifiers);
        }

        Check(window, "track-list-selection");
        window.Close();
        AssertAllMatched();
    }

    [AvaloniaFact]
    public async Task The_playing_tracks_with_one_playing_one_selected_and_two_skipped_match_their_baselines()
    {
        var window = ShowWindow();
        await FillAsync(window);
        await _nowPlaying.PlayNowAsync(_viewModel.TrackList.Rows.Tracks, 2);
        var panel = window.GetVisualDescendants().OfType<PlayingTracksView>().Single();
        UiWaitUntil(() => _viewModel.PlayerBar.IsPlaying && panel.Entries.Count > 2 && panel.PlayingEntry == panel.Entries[2].Id && panel.Texts!.Of(panel.Entries[^1]).Title != "", "row 2 plays");
        _viewModel.PlayerBar.SeekCommand.Execute(0.4);
        var time = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "TimeText");
        UiWaitUntil(() => time.Text == "0:01 / 0:03", "the time shows 0:01");
        var point = panel.TranslatePoint(panel.RowBounds(4).Center, window)!.Value;
        Click(window, point);
        window.MouseMove(new Point(400, 700)); // no hover
        _nowPlaying.ToggleSkip([panel.Entries[3].Id, panel.Entries[4].Id]);
        UiWaitUntil(() => panel.Skipped!.Count == 2, "two are skipped");

        CheckAtEveryScaling(window, "playing-tracks");
        window.Close();
        AssertAllMatched();
    }

    [AvaloniaFact]
    public async Task The_track_list_with_a_track_playing_matches_its_baseline()
    {
        var window = ShowWindow();
        var list = await FillAsync(window);
        await _nowPlaying.PlayNowAsync(_viewModel.TrackList.Rows.Tracks, 2);
        UiWaitUntil(() => _viewModel.PlayerBar.IsPlaying && list.PlayingTrack == list.Rows!.TrackAt(2), "row 2 plays");
        _viewModel.PlayerBar.SeekCommand.Execute(0.4);
        var time = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "TimeText");
        UiWaitUntil(() => time.Text == "0:01 / 0:03", "the time shows 0:01");

        Check(window, "track-list-playing");
        window.Close();
        AssertAllMatched();
    }

    /// <summary>Clicks the header-bar button named <paramref name="buttonName"/> and gives the items of the menu it opens.</summary>
    private static IReadOnlyList<MenuItem> OpenMenuOf(Window window, string buttonName)
    {
        var button = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == buttonName);
        Click(window, button);
        return [.. ((MenuFlyout)button.Flyout!).Items.OfType<MenuItem>()];
    }

    [AvaloniaFact]
    public void The_open_main_menu_matches_its_baseline()
    {
        // The Title button's menu, with Windows's Hotkeys on every OS (macOS has no Title button).
        var window = ShowWindow(HostOs.Windows);
        var menu = TopLevel.GetTopLevel(OpenMenuOf(window, "TitleButton")[0])!;

        CheckAtEveryScaling(menu, "main-menu");
        window.Close();
        AssertAllMatched();
    }

    [AvaloniaFact]
    public void The_open_controls_menu_with_a_check_mark_matches_its_baseline()
    {
        var window = ShowWindow(HostOs.Windows);
        _viewModel.PlayerBar.CycleRepeatCommand.Execute(null);
        UiWaitUntil(() => _viewModel.PlayerBar.Repeat == RepeatMode.All, "repeat is on");
        var controls = OpenMenuOf(window, "TitleButton").Single(i => (string?)i.Header == "Controls");
        controls.IsSubMenuOpen = true;
        Dispatcher.UIThread.RunJobs();
        var menu = TopLevel.GetTopLevel(controls.Items.OfType<MenuItem>().First())!;

        Check(menu, "controls-menu-repeat");
        CheckInKitaraDark(menu, "controls-menu-repeat-dark");

        // Its Shuffle Settings submenu ticks one choice of each of its two sets.
        var shuffle = controls.Items.OfType<MenuItem>().Single(i => (string?)i.Header == "Shuffle Settings");
        shuffle.IsSubMenuOpen = true;
        Dispatcher.UIThread.RunJobs();
        Check(TopLevel.GetTopLevel(shuffle.Items.OfType<MenuItem>().First())!, "controls-menu-shuffle");
        window.Close();
        AssertAllMatched();
    }

    [AvaloniaFact]
    public void The_open_quick_menu_with_its_theme_list_matches_its_baseline()
    {
        // The Menu button's menu, with Windows's Hotkeys on every OS (macOS has no Menu button);
        // with Preferences, so Edit Preferences shows, and Theme's list open.
        var window = ShowWindow(HostOs.Windows, sections: _ => []);
        var items = OpenMenuOf(window, "MenuButton");
        var menu = TopLevel.GetTopLevel(items[0])!;
        Check(menu, "quick-menu");
        CheckInKitaraDark(menu, "quick-menu-dark");
        var theme = items.Single(i => (string?)i.Header == "Theme");
        theme.IsSubMenuOpen = true;
        Dispatcher.UIThread.RunJobs();

        Check(TopLevel.GetTopLevel(theme.Items.OfType<MenuItem>().First())!, "quick-menu-theme");
        window.Close();
        AssertAllMatched();
    }

    [AvaloniaFact]
    public void The_preferences_dialog_on_each_tab_matches_its_baseline()
    {
        var window = ShowWindow(sections: w => AllSections(w, English));
        var preferences = OpenPreferences(window);
        var tabs = preferences.GetVisualDescendants().OfType<TabControl>().Single(t => t.Name == "Tabs");

        CheckAtEveryScaling(preferences, "preferences-general");
        tabs.SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        CheckAtEveryScaling(preferences, "preferences-layout1");
        tabs.SelectedIndex = 2;
        Dispatcher.UIThread.RunJobs();
        CheckAtEveryScaling(preferences, "preferences-hotkeys");
        tabs.SelectedIndex = 3;
        Dispatcher.UIThread.RunJobs();
        CheckAtEveryScaling(preferences, "preferences-player");
        if (AudioDevice.SupportsExclusive) // on the other systems the tab has no choice of the mode, as the images above show, so there is no such image of them
        {
            preferences.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "OutputMode").SelectedIndex = 1; // shows its warning
            Check(preferences, "preferences-player-exclusive");
        }

        tabs.SelectedIndex = 4;
        Dispatcher.UIThread.RunJobs();
        preferences.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "DoubleClickWhenPlaying").SelectedIndex = 1; // shows its note
        CheckAtEveryScaling(preferences, "preferences-now-playing");

        // Further down: the shuffle settings, with the artist slider in use.
        preferences.GetVisualDescendants().OfType<RadioButton>().Single(b => b.Name == "ShuffleArtist").IsChecked = true;
        preferences.GetVisualDescendants().OfType<CheckBox>().Single(b => b.Name == "ShuffleSelectByAlbum").IsChecked = true;
        preferences.GetVisualDescendants().OfType<RadioButton>().Single(b => b.Name == "ShuffleRecentlyAdded").BringIntoView();
        Dispatcher.UIThread.RunJobs();
        Check(preferences, "preferences-shuffle");
        CheckInKitaraDark(preferences, "preferences-shuffle-dark");
        preferences.GetVisualDescendants().OfType<RadioButton>().Single(b => b.Name == "ShuffleRandom").IsChecked = true;
        preferences.GetVisualDescendants().OfType<CheckBox>().Single(b => b.Name == "ShuffleSelectByAlbum").IsChecked = false;
        preferences.GetVisualDescendants().OfType<RadioButton>().Single(c => c.Name == "MainPanelHighlightColourText").BringIntoView();
        Check(preferences, "preferences-now-playing-end");
        CheckInKitaraDark(preferences, "preferences-now-playing-end-dark");
        preferences.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "DoubleClickWhenPlaying").SelectedIndex = 0; // closes without asking
        preferences.Close();
        window.Close();
        AssertAllMatched();
    }

    [AvaloniaFact]
    public void The_header_bar_with_command_buttons_and_its_editor_match_their_baselines()
    {
        _settings.Set(HeaderBarSettings.Buttons,
            [new HeaderButton("PlaybackPlayPause", "Play/Pause"), new HeaderButton(HeaderButton.Separator, ""), new HeaderButton("PlaybackStop", "Stop")]);
        var window = ShowWindow();

        Check(window, "header-bar-buttons");
        CheckInKitaraDark(window, "header-bar-buttons-dark");

        _ = window.ConfigureToolbarAsync();
        Dispatcher.UIThread.RunJobs();
        var editor = window.OwnedWindows.OfType<Kitara.App.Features.Toolbar.ToolbarEditorWindow>().Single();
        editor.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "ButtonList").SelectedIndex = 2;
        Check(editor, "toolbar-editor");
        editor.Close();
        window.Close();
        AssertAllMatched();
    }

    [AvaloniaFact]
    public void The_volume_pop_up_and_its_button_match_their_baselines_also_while_muted()
    {
        var window = ShowWindow();
        _viewModel.Volume.Set(0.7);
        var button = Part<Button>(window, "VolumeButton");
        Click(window, button);
        var popup = TopLevel.GetTopLevel(VolumePopup(window))!;

        CheckAtEveryScaling(popup, "volume-popup");

        _viewModel.Volume.ToggleMuteCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Check(popup, "volume-popup-muted");
        CheckInKitaraDark(popup, "volume-popup-muted-dark");
        button.Flyout!.Hide();
        window.MouseMove(new Point(400, 700)); // no hover
        Dispatcher.UIThread.RunJobs();
        Check(window, "volume-button-muted");
        CheckInKitaraDark(window, "volume-button-muted-dark");
        window.Close();
        AssertAllMatched();
    }

    [AvaloniaFact]
    public async Task The_equaliser_window_matches_its_baselines_off_with_a_preset_and_saving_one()
    {
        var window = ShowWindow();
        await window.Commands.RunAsync("ViewEqualiser");
        Dispatcher.UIThread.RunJobs();
        var equaliser = window.OwnedWindows.OfType<EqualiserWindow>().Single();
        Check(equaliser, "equaliser-off");

        _settings.Set(EqualiserSettings.IsOn, true);
        _settings.Set(EqualiserSettings.Preset, "Rock");
        CheckAtEveryScaling(equaliser, "equaliser");
        Click(equaliser, Part<RadioButton>(equaliser, "FifteenBands"));
        Check(equaliser, "equaliser-15-bands");

        Click(equaliser, Part<Button>(equaliser, "SavePresetButton"));
        var save = equaliser.OwnedWindows.OfType<SavePresetWindow>().Single();
        Part<TextBox>(save, "NameBox").Text = "AC/DC";
        Click(Part<Button>(save, "SaveButton"));
        Part<Button>(save, "CancelButton").Focus(); // no blinking caret
        Check(save, "equaliser-save-preset");
        window.Close();
        AssertAllMatched();
    }

    [AvaloniaFact]
    public async Task The_equaliser_window_matches_its_baselines_by_genre_and_with_a_tracks_own_preset()
    {
        TaggedMedia.Flac(_music, "own.flac", new TestTags(Title: "Own", Genre: "Jazz"));
        await AddMusicAsync(1);
        var window = ShowWindow();
        await window.Commands.RunAsync("ViewEqualiser");
        var equaliser = window.OwnedWindows.OfType<EqualiserWindow>().Single();
        _settings.Set(EqualiserSettings.IsOn, true);
        _settings.Set(EqualiserSettings.ByGenre, true);
        await PlayAsync(() => equaliser.GetVisualDescendants().OfType<Slider>().Any(slider => slider.Value != 0));
        Check(equaliser, "equaliser-by-genre");
        CheckInKitaraDark(equaliser, "equaliser-by-genre-dark");

        SetEqualiserName("Own", "Bass Booster");
        _settings.Set(EqualiserSettings.ByGenre, false);
        await PlayAsync(() => Part<Slider>(equaliser, "PreAmp").Value == -6);
        Check(equaliser, "equaliser-own-preset");
        Click(equaliser, Part<Button>(equaliser, "ResetButton"));
        Check(equaliser, "equaliser-own-preset-left");
        window.Close();
        AssertAllMatched();

        async Task PlayAsync(Func<bool> until)
        {
            var list = await _library.ReadTrackListAsync(new TrackListQuery([FieldCode.Title]), TestContext.Current.CancellationToken);
            await _nowPlaying.PlayNowAsync([list.TrackAt(0)], 0);
            UiWaitUntil(until, "the curve is shown");
        }
    }

    /// <summary>Nine FLAC tracks with every factory column's field set (one unrated, one rated 0).</summary>
    private async Task<TrackListView> FillAsync(Window window)
    {
        var tracks = new (string Artist, string Album, string Title, uint Year, string Genre, uint TrackNo, string? Rating)[]
        {
            ("Air", "Moon Safari", "La Femme d'Argent", 1998, "Electronic", 1, "100"),
            ("Air", "Moon Safari", "Sexy Boy", 1998, "Electronic", 2, "90"),
            ("Beach House", "Teen Dream", "Zebra", 2010, "Dream Pop", 1, "80"),
            ("Björk", "Homogenic", "Jóga", 1997, "Art Pop", 3, "60"),
            ("Cocteau Twins", "Heaven or Las Vegas", "Cherry-coloured Funk", 1990, "Dream Pop", 1, "70"),
            ("Daft Punk", "Discovery", "One More Time", 2001, "House", 1, "50"),
            ("Massive Attack", "Mezzanine", "Teardrop", 1998, "Trip Hop", 3, "30"),
            ("Portishead", "Dummy", "Roads", 1994, "Trip Hop", 9, null),
            ("Radiohead", "OK Computer", "Paranoid Android", 1997, "Alternative", 2, "0"),
        };
        for (var i = 0; i < tracks.Length; i++)
        {
            var t = tracks[i];
            var path = TaggedMedia.Flac(_music, $"{i}.flac", new TestTags(Title: t.Title, Artist: t.Artist, Album: t.Album, Year: t.Year, Genre: t.Genre, TrackNo: t.TrackNo));
            if (t.Rating is { } rating) TaggedMedia.Edit(path, file => file.Tag<TagLib.Ogg.XiphComment>(TagLib.TagTypes.Xiph).SetField("RATING", rating));
        }

        await AddMusicAsync(tracks.Length);
        return window.GetVisualDescendants().OfType<TrackListView>().Single();
    }

    /// <summary>
    /// Checks <paramref name="topLevel"/> in both Themes at render scaling 1 (<paramref name="name"/>
    /// and <paramref name="name"/><c>-dark</c>) and at each higher scaling (with <c>-150</c> and the
    /// like added), then puts scaling 1 back.
    /// </summary>
    private void CheckAtEveryScaling(TopLevel topLevel, string name)
    {
        Check(topLevel, name);
        CheckInKitaraDark(topLevel, name + "-dark");
        try
        {
            foreach (var scaling in HigherScalings)
            {
                topLevel.SetRenderScaling(scaling);
                var suffix = "-" + Math.Round(scaling * 100).ToString(System.Globalization.CultureInfo.InvariantCulture);
                Check(topLevel, name + suffix);
                CheckInKitaraDark(topLevel, name + "-dark" + suffix);
            }
        }
        finally
        {
            topLevel.SetRenderScaling(1);
            Dispatcher.UIThread.RunJobs();
        }
    }

    /// <summary>Fails with every mismatch the test found.</summary>
    private void AssertAllMatched() =>
        Assert.True(_mismatches.Count == 0, string.Join(Environment.NewLine, _mismatches));

    /// <summary>
    /// Switches every window to Kitara Dark, checks <paramref name="topLevel"/> against its baseline
    /// and switches back, with no awaiting in between: the theme is application-wide.
    /// </summary>
    private void CheckInKitaraDark(TopLevel topLevel, string name)
    {
        ActiveTheme.Show(Application.Current!.Resources, BuiltInTheme.KitaraDark);
        try
        {
            Check(topLevel, name);
        }
        finally
        {
            ActiveTheme.Show(Application.Current!.Resources, BuiltInTheme.KitaraLight);
            Dispatcher.UIThread.RunJobs();
        }
    }

    /// <summary>Checks <paramref name="window"/> against its baseline, noting a mismatch for <see cref="AssertAllMatched"/>.</summary>
    private void Check(TopLevel window, string name)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        // A button that was pressed grows back for a moment, and its text is drawn a little smaller until then.
        UiWaitUntil(
            () =>
            {
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                return window.GetVisualDescendants().OfType<Button>().All(button => button.RenderTransform is not { } moved || moved.Value.IsIdentity);
            },
            "every button has its size again");
        using var frame = window.CaptureRenderedFrame()!;
        var fileName = $"{name}.{OsName}.png";
        var baselinePath = Path.Combine(BaselineFolder(), fileName);

        string? problem = null;
        if (!File.Exists(baselinePath))
        {
            problem = $"there is no baseline {fileName}";
        }
        else
        {
            using var baseline = new Bitmap(baselinePath);
            problem = Compare(ReadPixels(frame), ReadPixels(baseline));
        }

        if (problem is null) return;
        var actualFolder = Path.Combine(AppContext.BaseDirectory, "snapshots-actual");
        Directory.CreateDirectory(actualFolder);
        var actualPath = Path.Combine(actualFolder, fileName);
        frame.Save(actualPath, PngBitmapEncoderOptions.Default);
        _mismatches.Add($"{name}: {problem}. The rendered image is at {actualPath}; if it is right, copy it over {baselinePath}.");
    }

    internal sealed record Pixels(int Width, int Height, byte[] Rgba);

    private static Pixels ReadPixels(Bitmap bitmap)
    {
        var size = bitmap.PixelSize;
        var bytes = new byte[size.Width * size.Height * 4];
        var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            bitmap.CopyPixels(new PixelRect(size), handle.AddrOfPinnedObject(), bytes.Length, size.Width * 4);
        }
        finally
        {
            handle.Free();
        }
        if (bitmap.Format != PixelFormat.Rgba8888)
        {
            for (var i = 0; i < bytes.Length; i += 4) (bytes[i], bytes[i + 2]) = (bytes[i + 2], bytes[i]);
        }
        return new Pixels(size.Width, size.Height, bytes);
    }

    /// <summary>What is wrong with <paramref name="actual"/>, or null when it matches <paramref name="baseline"/> within the tolerances.</summary>
    internal static string? Compare(Pixels actual, Pixels baseline)
    {
        if (actual.Width != baseline.Width || actual.Height != baseline.Height)
        {
            return $"the size is {actual.Width}x{actual.Height}, the baseline's {baseline.Width}x{baseline.Height}";
        }
        var different = 0;
        var largest = 0;
        (int X, int Y)? first = null;
        for (var i = 0; i < actual.Rgba.Length; i += 4)
        {
            var difference = 0;
            for (var c = 0; c < 3; c++) difference = Math.Max(difference, Math.Abs(actual.Rgba[i + c] - baseline.Rgba[i + c]));
            if (difference <= ChannelTolerance) continue;
            different++;
            largest = Math.Max(largest, difference);
            first ??= (i / 4 % actual.Width, i / 4 / actual.Width);
        }
        return different <= StrayPixels && largest <= StrayChannelTolerance
            ? null
            : $"{different} pixels differ by more than {ChannelTolerance} in a channel (at most {largest}), the first at {first}";
    }
}
