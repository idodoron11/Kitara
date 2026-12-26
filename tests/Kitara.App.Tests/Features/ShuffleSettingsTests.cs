using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.App.Features.NowPlaying;
using Kitara.App.Features.Preferences;
using Kitara.App.Features.Startup;
using Kitara.Fields;
using Kitara.Platform;
using Kitara.Playback;
using Kitara.Settings;
using Kitara.Tags.Tests;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests.Features;

/// <summary>The shuffle settings from the main window: the Preferences dialog, the Controls menu, and what they do to the order.</summary>
public sealed class ShuffleSettingsTests : PlaybackTestBase
{
    private readonly SettingsStore _settings;
    private readonly MainWindowViewModel _viewModel;

    public ShuffleSettingsTests()
    {
        _settings = SettingsStore.Open(Path.Combine(_folder, "settings"), NullLogger<SettingsStore>.Instance);
        _viewModel = new MainWindowViewModel(_nowPlaying, _library, _settings);
    }

    public override void Dispose()
    {
        _viewModel.Dispose();
        _settings.Dispose();
        base.Dispose();
    }

    private sealed class NoExit : IApplicationExit
    {
        public void Exit()
        {
        }

        public void Restart()
        {
        }
    }

    private MainWindow ShowWindow(HostOs os)
    {
        var window = new MainWindow
        {
            HostOs = os,
            DataContext = _viewModel,
            Settings = _settings,
            Preferences = new PreferencesDialog(new PreferencesContext(_settings, new NoExit()), () => [new ShuffleSection()]),
        };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static T Part<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static PreferencesWindow OpenPreferences(MainWindow window)
    {
        _ = window.Commands.RunAsync("EditPreferences");
        Dispatcher.UIThread.RunJobs();
        return window.OwnedWindows.OfType<PreferencesWindow>().Single();
    }

    private static void Save(PreferencesWindow preferences)
    {
        Part<Button>(preferences, "SaveButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>The ticked items of Controls ▸ Shuffle Settings.</summary>
    private static string[] Ticked(MainWindow window)
    {
        var submenu = MainMenuDriver.Find(window, "Controls", "Shuffle Settings");
        var items = submenu.Items.OfType<MenuItem>().ToList();
        Assert.All(items, item => Assert.Equal(MenuItemToggleType.Radio, item.ToggleType));
        string[] ticked = [.. items.Where(item => item.IsChecked).Select(item => (string)item.Header!)];
        Part<Button>(window, "TitleButton").Flyout!.Hide();
        return ticked;
    }

    private static void Choose(MainWindow window, string item)
    {
        MainMenuDriver.Click(window, "Controls", "Shuffle Settings", item);
        Part<Button>(window, "TitleButton").Flyout!.Hide();
    }

    [AvaloniaFact]
    public void The_dialog_starts_with_the_defaults_and_keeps_what_is_chosen()
    {
        var window = ShowWindow(HostOs.Windows);
        var preferences = OpenPreferences(window);
        Assert.True(Part<RadioButton>(preferences, "ShuffleRandom").IsChecked);
        Assert.Equal((0.0, false), (Part<Slider>(preferences, "ShuffleSameArtistBias").Value, Part<Slider>(preferences, "ShuffleSameArtistBias").IsEnabled));
        Assert.False(Part<CheckBox>(preferences, "ShuffleSelectByAlbum").IsChecked);
        Assert.Equal((false, false), (Part<CheckBox>(preferences, "ShuffleAlbumTracks").IsChecked, Part<CheckBox>(preferences, "ShuffleAlbumTracks").IsEnabled));

        Part<RadioButton>(preferences, "ShuffleArtist").IsChecked = true;
        Assert.True(Part<Slider>(preferences, "ShuffleSameArtistBias").IsEnabled);
        Part<Slider>(preferences, "ShuffleSameArtistBias").Value = -0.25;
        Part<CheckBox>(preferences, "ShuffleSelectByAlbum").IsChecked = true;
        Assert.True(Part<CheckBox>(preferences, "ShuffleAlbumTracks").IsEnabled);
        Part<CheckBox>(preferences, "ShuffleAlbumTracks").IsChecked = true;
        Save(preferences);

        Assert.Equal(new ShuffleSettings(ShuffleBy.Album, ShuffleAlbumTracks: true, ShuffleMode.Artist, -0.25), _viewModel.NowPlayingPreferences.ShuffleSettings);
        preferences = OpenPreferences(window);
        Assert.True(Part<RadioButton>(preferences, "ShuffleArtist").IsChecked);
        Assert.Equal(-0.25, Part<Slider>(preferences, "ShuffleSameArtistBias").Value);
        Part<RadioButton>(preferences, "ShuffleHigherRated").IsChecked = true;
        Assert.False(Part<Slider>(preferences, "ShuffleSameArtistBias").IsEnabled);
        Save(preferences);
        Assert.Equal(ShuffleMode.HigherRated, _settings.Get(NowPlayingSettings.ShuffleMode));
        window.Close();
    }

    [AvaloniaFact]
    public void The_menu_ticks_the_mode_and_what_is_picked_and_changes_them()
    {
        var window = ShowWindow(HostOs.Windows);
        Assert.Equal(["Shuffle Randomly", "Shuffle Tracks Individually"], Ticked(window));

        foreach (var (item, mode) in new[]
        {
            ("Shuffle with Higher Rated Tracks First", ShuffleMode.HigherRated),
            ("Shuffle with Recent Tracks First", ShuffleMode.RecentlyAdded),
            ("Shuffle Randomly", ShuffleMode.Random),
        })
        {
            Choose(window, item);
            Assert.Equal(mode, _settings.Get(NowPlayingSettings.ShuffleMode));
            Assert.Equal([item, "Shuffle Tracks Individually"], Ticked(window));
        }

        Choose(window, "Shuffle Tracks by Album");
        Assert.Equal(ShuffleBy.Album, _settings.Get(NowPlayingSettings.ShuffleBy));
        Assert.Equal(["Shuffle Randomly", "Shuffle Tracks by Album"], Ticked(window));
        window.Close();
    }

    [AvaloniaFact]
    public void The_menus_artist_items_move_the_slider_to_their_side_and_leave_it_when_it_is_there()
    {
        var window = ShowWindow(HostOs.Windows);
        Choose(window, "Shuffle with Same Artist Bias");
        Assert.Equal((ShuffleMode.Artist, 0.5), (_settings.Get(NowPlayingSettings.ShuffleMode), _settings.Get(NowPlayingSettings.ShuffleSameArtistBias)));
        Assert.Contains("Shuffle with Same Artist Bias", Ticked(window));

        Choose(window, "Shuffle with Different Artist Bias");
        Assert.Equal(-0.5, _settings.Get(NowPlayingSettings.ShuffleSameArtistBias));
        Assert.Contains("Shuffle with Different Artist Bias", Ticked(window));

        _settings.Set(NowPlayingSettings.ShuffleSameArtistBias, -0.9);
        Choose(window, "Shuffle Randomly");
        Choose(window, "Shuffle with Different Artist Bias");
        Assert.Equal(-0.9, _settings.Get(NowPlayingSettings.ShuffleSameArtistBias));

        _settings.Set(NowPlayingSettings.ShuffleSameArtistBias, 0); // the middle: some item is ticked there too
        Assert.Contains("Shuffle with Same Artist Bias", Ticked(window));
        window.Close();
    }

    [AvaloniaFact]
    public void The_macOS_menu_ticks_the_mode_as_it_changes()
    {
        var window = ShowWindow(HostOs.MacOS);
        string[] TickedNow() =>
        [
            .. NativeMenu.GetMenu(window)!.Items.OfType<NativeMenuItem>().Single(i => i.Header == "Controls")
                .Menu!.Items.OfType<NativeMenuItem>().Single(i => i.Header == "Shuffle Settings")
                .Menu!.Items.OfType<NativeMenuItem>().Where(i => i.IsChecked).Select(i => i.Header!),
        ];
        Assert.Equal(["Shuffle Randomly", "Shuffle Tracks Individually"], TickedNow());

        _settings.Set(NowPlayingSettings.ShuffleMode, ShuffleMode.RecentlyAdded);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(["Shuffle with Recent Tracks First", "Shuffle Tracks Individually"], TickedNow());
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_settings_order_the_list_from_the_start_and_as_they_change()
    {
        var music = Directory.CreateDirectory(Path.Combine(_folder, "music")).FullName;
        foreach (var album in "ABCD")
        {
            for (uint track = 1; track <= 3; track++) TaggedMedia.Mp3(music, $"{album}{track}.mp3", new TestTags(Title: $"{album}{track}", Artist: "Artist", Album: $"{album}", TrackNo: track));
        }

        await _library.ScanAsync([music], TestContext.Current.CancellationToken);
        async Task<bool> AlbumsAreWholeAsync(NowPlaying nowPlaying)
        {
            await nowPlaying.PlayLibraryShuffledAsync();
            return nowPlaying.Current.Entries.Select(entry => Path.GetFileName(entry.Path)[0]).Chunk(3).All(album => album.Distinct().Count() == 1);
        }

        Assert.False(await AlbumsAreWholeAsync(_nowPlaying) && await AlbumsAreWholeAsync(_nowPlaying));
        _settings.Set(NowPlayingSettings.ShuffleBy, ShuffleBy.Album);
        Assert.True(await AlbumsAreWholeAsync(_nowPlaying));

        // The next start.
        using var nowPlaying = new NowPlaying(_player, _library, NullLogger<NowPlaying>.Instance);
        using var viewModel = new MainWindowViewModel(nowPlaying, _library, _settings);
        Assert.True(await AlbumsAreWholeAsync(nowPlaying));
    }
}
