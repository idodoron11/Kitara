using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Kitara.App.Features.NowPlaying;
using Kitara.App.Features.Preferences;
using Kitara.Audio;
using Kitara.Audio.Tests;
using Kitara.Fields;
using Kitara.Library;
using Kitara.Platform;
using Kitara.Playback;
using Kitara.Playback.Tests;
using Kitara.Settings;
using Kitara.Tags.Tests;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests.Features;

/// <summary>Crossfade from the main window: the Player tab, the Controls menu, and what then shows and sounds.</summary>
public sealed class CrossfadeTests : MainWindowTestBase
{
    private const int Rate = 48000;

    private static readonly CrossfadeSettings Defaults = new(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(0.5), ExceptAlbums: true, WhenSkipping: false);

    private CrossfadeSettings? InEffect => _viewModel.NowPlayingPreferences.CrossfadeSettings;

    private static void Save(PreferencesWindow preferences) => Click(Part<Button>(preferences, "SaveButton"));

    [AvaloniaFact]
    public void The_player_tab_starts_with_the_defaults_and_keeps_what_is_chosen()
    {
        var window = ShowWindow(sections: w => [new SoundEffectsSection(w.Commands)]);
        var preferences = OpenPreferences(window);
        var (crossfade, period) = (Part<CheckBox>(preferences, "Crossfade"), Part<NumericUpDown>(preferences, "CrossfadePeriod"));
        var (fadeIn, exceptAlbums) = (Part<NumericUpDown>(preferences, "CrossfadeFadeIn"), Part<CheckBox>(preferences, "CrossfadeExceptAlbums"));
        Assert.Null(InEffect);
        var whenSkipping = Part<CheckBox>(preferences, "CrossfadeWhenSkipping");
        Assert.Equal((false, 5m, 0.5m, true, false), (crossfade.IsChecked, period.Value, fadeIn.Value, exceptAlbums.IsChecked, whenSkipping.IsChecked));
        Assert.Equal((1m, 30m, 0m, 10m), (period.Minimum, period.Maximum, fadeIn.Minimum, fadeIn.Maximum));
        Assert.False(period.IsEffectivelyEnabled || fadeIn.IsEffectivelyEnabled || exceptAlbums.IsEffectivelyEnabled || whenSkipping.IsEffectivelyEnabled);

        crossfade.IsChecked = true;
        Assert.True(period.IsEffectivelyEnabled && fadeIn.IsEffectivelyEnabled && exceptAlbums.IsEffectivelyEnabled && whenSkipping.IsEffectivelyEnabled);
        Save(preferences);
        Assert.Equal(Defaults, InEffect);

        preferences = OpenPreferences(window);
        Part<NumericUpDown>(preferences, "CrossfadePeriod").Value = 12;
        Part<NumericUpDown>(preferences, "CrossfadeFadeIn").Value = 0;
        Part<CheckBox>(preferences, "CrossfadeExceptAlbums").IsChecked = false;
        Part<CheckBox>(preferences, "CrossfadeWhenSkipping").IsChecked = true;
        Save(preferences);
        window.Close();
        ReopenSettings();

        Assert.Equal(new CrossfadeSettings(TimeSpan.FromSeconds(12), TimeSpan.Zero, ExceptAlbums: false, WhenSkipping: true), InEffect);
        window = ShowWindow(sections: w => [new SoundEffectsSection(w.Commands)]);
        preferences = OpenPreferences(window);
        Assert.Equal((12m, 0m), (Part<NumericUpDown>(preferences, "CrossfadePeriod").Value, Part<NumericUpDown>(preferences, "CrossfadeFadeIn").Value));
        Part<NumericUpDown>(preferences, "CrossfadePeriod").Value = null; // emptied
        Save(preferences);
        Assert.Equal(TimeSpan.FromSeconds(5), InEffect!.Period);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(0, -1, 1, 0)]
    [InlineData(1000, 11, 30, 10)]
    public void Numbers_out_of_range_in_the_settings_file_are_brought_into_it(double period, double fadeIn, double expectedPeriod, double expectedFadeIn)
    {
        _settings.Set(NowPlayingSettings.Crossfade, true);
        _settings.Set(NowPlayingSettings.CrossfadePeriod, period);
        _settings.Set(NowPlayingSettings.CrossfadeFadeIn, fadeIn);

        Assert.Equal(Defaults with { Period = TimeSpan.FromSeconds(expectedPeriod), FadeIn = TimeSpan.FromSeconds(expectedFadeIn) }, InEffect);
    }

    [AvaloniaFact]
    public void The_controls_menu_turns_it_on_and_off_and_ticks_it_while_it_is_on()
    {
        var window = ShowWindow(HostOs.Windows);
        foreach (var on in new[] { false, true, false })
        {
            var item = MainMenuDriver.Find(window, "Controls", "Crossfade");
            Assert.Equal((MenuItemToggleType.CheckBox, on), (item.ToggleType, item.IsChecked));
            Assert.Equal(on, _settings.Get(NowPlayingSettings.Crossfade));
            Click(item);
            Part<Button>(window, "TitleButton").Flyout!.Hide();
        }

        window.Close();
    }

    [AvaloniaFact]
    public void The_macOS_menu_ticks_it_as_it_changes()
    {
        var window = ShowWindow(HostOs.MacOS);
        NativeMenuItem Item() => NativeMenu.GetMenu(window)!.Items.OfType<NativeMenuItem>().Single(i => i.Header == "Controls")
            .Menu!.Items.OfType<NativeMenuItem>().Single(i => i.Header == "Crossfade");
        Assert.Equal((MenuItemToggleType.CheckBox, false), (Item().ToggleType, Item().IsChecked));

        _settings.Set(NowPlayingSettings.Crossfade, true);
        Dispatcher.UIThread.RunJobs();

        Assert.True(Item().IsChecked);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Each_setting_changes_how_the_next_track_follows_the_one_that_plays()
    {
        TaggedMedia.Mp3(_music, "1.mp3", new TestTags(Album: "X", TrackNo: 1));
        TaggedMedia.Mp3(_music, "2.mp3", new TestTags(Album: "X", TrackNo: 2));
        await _library.ScanAsync([_music], TestContext.Current.CancellationToken);
        SetLengths(TimeSpan.FromSeconds(100)); // that of the scripted player
        var tracks = await _library.ReadTrackListAsync(new TrackListQuery([FieldCode.TrackNo]), TestContext.Current.CancellationToken);
        using var player = new ScriptedPlayer();
        using var nowPlaying = new NowPlaying(player, _library, NullLogger<NowPlaying>.Instance);
        using var preferences = new NowPlayingPreferences(nowPlaying, _settings);
        await nowPlaying.PlayNowAsync(tracks.Tracks, 0);
        nowPlaying.Seek(TimeSpan.FromSeconds(99));
        void Follows(double? period, double fadeIn = 0)
        {
            var expected = period is { } seconds ? new Crossfade(TimeSpan.FromSeconds(seconds), TimeSpan.FromSeconds(fadeIn)) : null;
            Assert.True(
                SpinWait.SpinUntil(() => player.Next is not null && player.NextOverlaps == expected && !player.IsNextHeld, TimeSpan.FromSeconds(10)),
                $"{player.NextOverlaps?.ToString() ?? "no crossfade"}, not {expected?.ToString() ?? "none"}");
        }

        Follows(null);
        _settings.Set(NowPlayingSettings.CrossfadeExceptAlbums, false);
        _settings.Set(NowPlayingSettings.Crossfade, true);
        Follows(5, 0.5);
        _settings.Set(NowPlayingSettings.CrossfadePeriod, 8);
        Follows(8, 0.5);
        _settings.Set(NowPlayingSettings.CrossfadeFadeIn, 2);
        Follows(8, 2);
        _settings.Set(NowPlayingSettings.CrossfadeExceptAlbums, true);
        Follows(null);
        _settings.Set(NowPlayingSettings.CrossfadeExceptAlbums, false);
        Follows(8, 2);
        _settings.Set(NowPlayingSettings.Crossfade, false);
        Follows(null);
    }

    [AvaloniaFact]
    public async Task With_skips_crossfading_next_shows_and_starts_the_new_track_while_the_old_one_still_sounds()
    {
        // One on each side.
        TestMedia.WriteWav(_music, "First.wav", Rate, 20 * Rate, _ => (8000, 0));
        TestMedia.WriteWav(_music, "Second.wav", Rate, 30 * Rate, _ => (0, 8000));
        await AddMusicAsync(2);
        _settings.Set(NowPlayingSettings.CrossfadePeriod, 2);
        _settings.Set(NowPlayingSettings.Crossfade, true);
        var window = ShowWindow(HostOs.Windows);
        await _nowPlaying.PlayNowAsync([.. Enumerable.Range(0, 2).Select(row => _viewModel.TrackList.Rows.TrackAt(row))], 0);
        var last = (Left: 0f, Right: 0f);
        void Hear(double seconds)
        {
            var buffer = new float[480 * 2];
            var left = (int)(seconds * Rate);
            UiWaitUntil(() =>
            {
                for (var got = 1; got > 0 && left > 0; left -= got)
                {
                    got = _capture.Drain(buffer.AsSpan(0, Math.Min(480, left) * 2));
                    if (got > 0) last = (buffer[(got * 2) - 2], buffer[(got * 2) - 1]);
                }

                return left == 0;
            }, $"{seconds} s are heard");
        }

        async Task NextAsync(string shown)
        {
            Press(window, Key.MediaNextTrack);
            await _nowPlaying.QueueLastAsync([]);
            await _player.HoldNextAsync();
            await _nowPlaying.QueueLastAsync([]);
            UiWaitUntil(() => _viewModel.PlayerBar.DisplayName == shown, "it shows");
        }

        Hear(1);
        await NextAsync("Second"); // the setting is off
        Hear(0.4);
        Assert.Equal(0, last.Right);
        Hear(1);
        Assert.Equal(0, last.Left);

        _settings.Set(NowPlayingSettings.CrossfadeWhenSkipping, true);
        _nowPlaying.SetRepeat(RepeatMode.All);
        await NextAsync("First"); // before anything of it is heard
        UiWaitUntil(() => _viewModel.PlayingTracks.PlayingEntry == _viewModel.PlayingTracks.Entries[0].Id, "the list shows it");
        Assert.Equal("0:20", _viewModel.PlayerBar.TotalText);
        Hear(1);
        Assert.True(last is { Left: > 0, Right: > 0 }, "both are heard");
        Hear(1.5);
        Assert.True(last is { Left: > 0, Right: 0 }, "only the new one is heard");
        UiWaitUntil(() => _nowPlaying.Current.Position > TimeSpan.FromSeconds(2.4), "the position is that of the new one");
        window.Close();
    }

    private void SetLengths(TimeSpan length)
    {
        using var database = new SqliteConnection($"Data Source={Path.Combine(_library.Folder, SqliteLibrary.DatabaseFileName)};Pooling=False");
        database.Open();
        using var update = database.CreateCommand();
        update.CommandText = $"UPDATE track SET f{(int)FieldCode.FileDuration} = {length.Ticks}";
        Assert.Equal(2, update.ExecuteNonQuery());
    }

    [AvaloniaFact]
    public async Task Turned_on_while_a_track_plays_the_next_one_shows_from_the_start_of_the_overlap()
    {
        TestMedia.WriteToneWav(_music, "First.wav", Rate, 6 * Rate);
        TestMedia.WriteToneWav(_music, "Second.wav", Rate, 6 * Rate);
        await AddMusicAsync(2);
        _settings.Set(NowPlayingSettings.CrossfadePeriod, 2);
        var window = ShowWindow(HostOs.Windows);
        var heard = 0;
        void HearUntil(double seconds)
        {
            var buffer = new float[480 * 2];
            var frames = (int)(seconds * Rate);
            UiWaitUntil(() =>
            {
                for (var got = 1; got > 0 && heard < frames; heard += got) got = _capture.Drain(buffer.AsSpan(0, Math.Min(480, frames - heard) * 2));
                return heard >= frames;
            }, $"{seconds} s are heard");
        }

        await _nowPlaying.PlayNowAsync([.. Enumerable.Range(0, 2).Select(row => _viewModel.TrackList.Rows.TrackAt(row))], 0);
        HearUntil(1);

        MainMenuDriver.Click(window, "Controls", "Crossfade");
        // Until Now Playing and then the player have heard of it; after that Now Playing has to let the next start again.
        await _nowPlaying.QueueLastAsync([]);
        await _player.HoldNextAsync();
        await _nowPlaying.QueueLastAsync([]);
        HearUntil(3.9);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("First", _viewModel.PlayerBar.DisplayName);

        // In real time or less, as nothing says when the new one is ready.
        UiWaitUntil(() =>
        {
            heard += _capture.Drain(new float[240 * 2]);
            return _viewModel.PlayerBar.DisplayName == "Second";
        }, "the player bar shows the new one");
        Assert.InRange(heard, 4 * Rate, (6 * Rate) - 1); // while the other still sounds
        Assert.Equal(_viewModel.PlayingTracks.Entries[1].Id, _viewModel.PlayingTracks.PlayingEntry);
        Assert.Equal("0:06", _viewModel.PlayerBar.TotalText);
        Assert.Equal(PlayerState.Playing, _nowPlaying.Current.State);
        window.Close();
    }
}
