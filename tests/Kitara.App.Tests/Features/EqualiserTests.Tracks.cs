using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Kitara.App.Features.Equaliser;
using Kitara.Audio;
using Kitara.Audio.Tests;
using Kitara.Fields;
using Kitara.Library;
using Kitara.Playback;
using Kitara.Tags.Tests;

namespace Kitara.App.Tests.Features;

// The curve by the playing Track: its own preset, or the one of its genre.
public sealed partial class EqualiserTests
{
    private const double Cut = 0.501187; // −6 dB

    /// <summary>
    /// Adds four Tracks of a constant level: Own with the preset Mine, which is only a gain of −6 dB, Lost with one that does not exist, Jazz with that
    /// genre, and Plain with neither.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, TrackId>> AddTracksAsync()
    {
        _presets.Save("Mine", new EqualiserCurve(-6, new double[15]));
        string[] titles = ["Own", "Lost", "Jazz", "Plain"];
        foreach (var title in titles)
        {
            TaggedMedia.Edit(TestMedia.WriteWav(_music, title + ".wav", 48000, 20 * 48000, _ => ((short)(Plain * short.MaxValue), (short)(Plain * short.MaxValue))), file =>
            {
                file.Tag.Title = title;
                file.Tag.Genres = title is "Jazz" or "Own" ? ["Jazz"] : [];
            });
        }

        await AddMusicAsync(titles.Length);
        SetEqualiserName("Own", "Mine");
        SetEqualiserName("Lost", "Gone");
        var list = await _library.ReadTrackListAsync(new TrackListQuery([FieldCode.Title]), TestContext.Current.CancellationToken);
        return Enumerable.Range(0, list.Count).ToDictionary(row => list.Value(row, FieldCode.Title).Text!, list.TrackAt);
    }

    private string? PlayingTitle => _nowPlaying.Current.Playing?.Fields[FieldCode.Title].Text;

    private void PlayTrack(IReadOnlyDictionary<string, TrackId> tracks, params string[] titles)
    {
        _nowPlaying.PlayNowAsync([.. titles.Select(title => tracks[title])], 0).Wait(TestContext.Current.CancellationToken);
        UiWaitUntil(() => _viewModel.PlayerBar.IsPlaying && PlayingTitle == titles[0], $"{titles[0]} plays");
    }

    private void Next(string title)
    {
        _nowPlaying.Next();
        UiWaitUntil(() => PlayingTitle == title, $"{title} plays");
    }

    private static string? Said(EqualiserWindow equaliser) => Part<TextBlock>(equaliser, "TrackPreset").Text;

    private static IEnumerable<double> JazzGains => EqualiserPresets.BuiltIn.Single(p => p.Name == "Jazz").Curve.Gains;

    [AvaloniaFact]
    public async Task By_genre_the_sliders_show_the_playing_tracks_curve_and_cannot_be_moved_also_after_a_restart()
    {
        var tracks = await AddTracksAsync();
        _settings.Set(EqualiserSettings.Preset, "Rock");
        var window = ShowWindow();
        var equaliser = await ShowEqualiserAsync(window);
        var save = Part<Button>(equaliser, "SavePresetButton");
        bool CanMove() => Bands(equaliser).Append(PreAmp(equaliser)).Any(slider => slider.IsEffectivelyEnabled);
        Assert.True(CanMove() && save.IsEnabled);

        Choose(equaliser, "Auto-Select by Genre");
        Assert.False(CanMove() || save.IsEnabled || Part<Button>(equaliser, "DeletePresetButton").IsEnabled);
        Assert.All(Gains(equaliser), gain => Assert.Equal(0, gain)); // nothing plays
        Assert.All(Bands(equaliser), slider => Assert.True(ToolTip.GetShowOnDisabled(slider))); // with the gain
        PlayTrack(tracks, "Jazz", "Plain");
        UiWaitUntil(() => Gains(equaliser).SequenceEqual(JazzGains), "it shows Jazz");
        Assert.Null(Said(equaliser));
        Next("Plain");
        UiWaitUntil(() => Gains(equaliser).All(gain => gain == 0), "it is flat");

        window.Close();
        ReopenSettings();
        equaliser = await ShowEqualiserAsync(ShowWindow());
        Assert.Equal("Auto-Select by Genre", Shown(equaliser));
        Assert.False(CanMove());
        Choose(equaliser, "Rock");
        Assert.True(CanMove());
        Assert.Equal(("Rock", 5.9), (Shown(equaliser), Gains(equaliser).First()));
    }

    [AvaloniaFact]
    public async Task A_tracks_own_preset_is_shown_and_heard_until_the_user_changes_the_curve_and_then_again_from_the_next_track()
    {
        var tracks = await AddTracksAsync();
        _settings.Set(EqualiserSettings.IsOn, true);
        _settings.Set(EqualiserSettings.Preset, "Rock");
        var equaliser = await ShowEqualiserAsync(ShowWindow());
        PlayTrack(tracks, "Own", "Plain", "Own");
        UiWaitUntil(() => PreAmp(equaliser).Value == -6, "it shows the Track's");
        Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(Part<TextBlock>(equaliser, "TrackPreset"))); // read out when it comes
        Assert.Equal(("This track has its own preset, “Mine”.", "Rock", 15), (Said(equaliser), Shown(equaliser), Bands(equaliser).Count));
        AssertHeard(Plain * Cut);
        _nowPlaying.Pause();
        UiWaitUntil(() => _nowPlaying.Current.State == PlayerState.Paused, "it is paused");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(("This track has its own preset, “Mine”.", -6.0), (Said(equaliser), PreAmp(equaliser).Value));

        // From the curve that is shown, not from Rock.
        PreAmp(equaliser).SetCurrentValue(RangeBase.ValueProperty, -3);
        AssertUsersCurve();
        _nowPlaying.Play();
        UiWaitUntil(() => _nowPlaying.Current.State == PlayerState.Playing, "it goes on");
        Dispatcher.UIThread.RunJobs();
        AssertUsersCurve();
        AssertHeard(Plain * Math.Pow(10, -3 / 20.0));

        void AssertUsersCurve() => Assert.Equal(("This track has its own preset, “Mine”. Yours is used until it ends.", "Manual", 15), (Said(equaliser), Shown(equaliser), Bands(equaliser).Count));
        Assert.Equal(new EqualiserCurve(-3, new double[15]), EqualiserSettings.ChosenIn(_settings, _presets).Curve);

        // The rest of the change is all from there, too.
        Bands(equaliser)[3].SetCurrentValue(RangeBase.ValueProperty, 5);
        Assert.Equal((-3, 5), (PreAmp(equaliser).Value, Bands(equaliser)[3].Value));

        Next("Plain");
        UiWaitUntil(() => Said(equaliser) is null, "it says nothing of a preset");
        Assert.Equal(-3, PreAmp(equaliser).Value);
        Next("Own");
        UiWaitUntil(() => PreAmp(equaliser).Value == -6, "it shows the Track's again");
        Assert.Equal("This track has its own preset, “Mine”.", Said(equaliser));

        _nowPlaying.Stop();
        UiWaitUntil(() => Said(equaliser) is null, "nothing plays");
        Assert.Equal(-3, PreAmp(equaliser).Value);
    }

    [AvaloniaTheory]
    [InlineData("click", true)]
    [InlineData("Enter", true)]
    [InlineData("Space", true)]
    [InlineData("Escape", false)]
    [InlineData("close", false)]
    [InlineData("move and Escape", false)]
    [InlineData("deselect", false)]
    public async Task Picking_the_preset_that_is_selected_already_counts_but_not_opening_and_closing_the_list(string how, bool counts)
    {
        var tracks = await AddTracksAsync();
        _settings.Set(EqualiserSettings.Preset, "Rock");
        var equaliser = await ShowEqualiserAsync(ShowWindow());
        PlayTrack(tracks, "Own");
        UiWaitUntil(() => PreAmp(equaliser).Value == -6, "it shows the Track's");
        var picker = Picker(equaliser);
        Click(equaliser, picker);
        Assert.True(picker.IsDropDownOpen);
        var line = picker.ContainerFromIndex(picker.SelectedIndex)!;
        UiWaitUntil(() => line.IsKeyboardFocusWithin && line.Bounds.Width > 0, "the list is open");
        Assert.False(_nowPlaying.PlayingEqualiser!.IsPresetLeft);

        switch (how)
        {
            case "click":
                var list = TopLevel.GetTopLevel(line)!;
                var place = line.TranslatePoint(new Point(line.Bounds.Width / 2, line.Bounds.Height / 2), list)!.Value;
                list.MouseDown(place, MouseButton.Left);
                list.MouseUp(place, MouseButton.Left);
                break;
            case "Enter": Press(equaliser, Key.Enter); break;
            case "Space": Press(equaliser, Key.Space); break;
            case "close": picker.IsDropDownOpen = false; break;
            case "deselect":
                Press(equaliser, Key.Space, RawInputModifiers.Control);
                Press(equaliser, Key.Escape);
                break;
            default:
                if (how.StartsWith("move", StringComparison.Ordinal))
                {
                    Press(equaliser, Key.Down);
                    Press(equaliser, Key.Up);
                }

                Press(equaliser, Key.Escape);
                break;
        }

        Dispatcher.UIThread.RunJobs();
        Assert.Equal((false, "Rock"), (picker.IsDropDownOpen, Shown(equaliser)));
        Assert.Equal((counts, counts ? 0 : -6), (_nowPlaying.PlayingEqualiser!.IsPresetLeft, PreAmp(equaliser).Value));
    }

    [AvaloniaTheory]
    [InlineData("reset", 0, 15)]
    [InlineData("bands", -6, 10)]
    [InlineData("Manual", 0, 10)]
    [InlineData("Bass Booster", -6, 10)]
    [InlineData("save", -6, 15)]
    public async Task Every_way_to_change_the_curve_counts_also_one_that_leaves_the_settings_as_they_were(string change, double preAmp, int bands)
    {
        var tracks = await AddTracksAsync();
        _settings.Set(EqualiserSettings.Preset, change switch { "Manual" => "Rock", "save" => "Mine", _ => null });
        if (change == "reset") _settings.Set(EqualiserSettings.Manual, new ManualCurve(0, new double[15])); // what it makes
        var equaliser = await ShowEqualiserAsync(ShowWindow());
        PlayTrack(tracks, "Own");
        UiWaitUntil(() => PreAmp(equaliser).Value == -6 && Bands(equaliser).Count == 15, "it shows the Track's");

        switch (change)
        {
            case "reset":
                Click(equaliser, Part<Button>(equaliser, "ResetButton"));
                break;
            case "bands":
                Click(equaliser, Part<RadioButton>(equaliser, "TenBands"));
                break;
            case "save":
                var dialog = OpenSave(equaliser);
                SaveAs(dialog, "Mine");
                Answer(dialog, "You already have a preset “Mine”. Replace it?", "YesButton");
                UiWaitUntil(() => !dialog.IsVisible, "it is saved");
                break;
            default:
                Choose(equaliser, change);
                break;
        }

        Assert.EndsWith("Yours is used until it ends.", Said(equaliser));
        Assert.Equal((preAmp, bands), (PreAmp(equaliser).Value, Bands(equaliser).Count));
        Assert.True(_nowPlaying.PlayingEqualiser!.IsPresetLeft);
    }

    [AvaloniaFact]
    public async Task On_and_off_and_by_genre_leave_a_tracks_own_preset_in_use()
    {
        var tracks = await AddTracksAsync();
        var window = ShowWindow();
        var equaliser = await ShowEqualiserAsync(window);
        PlayTrack(tracks, "Own");
        UiWaitUntil(() => PreAmp(equaliser).Value == -6, "it shows the Track's");
        AssertHeard(Plain); // off
        await window.Commands.RunAsync("GeneralToggleEqualiser");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("This track has its own preset, “Mine”.", Said(equaliser));
        AssertHeard(Plain * Cut);

        Click(equaliser, Part<Button>(equaliser, "ResetButton"));
        AssertHeard(Plain);
        Choose(equaliser, "Auto-Select by Genre"); // it wins over its genre
        Assert.Equal(("This track has its own preset, “Mine”.", -6.0), (Said(equaliser), PreAmp(equaliser).Value));
        AssertHeard(Plain * Cut);
    }

    [AvaloniaFact]
    public async Task A_tracks_own_preset_that_does_not_exist_is_flat_until_it_does()
    {
        var tracks = await AddTracksAsync();
        _settings.Set(EqualiserSettings.Preset, "Rock");
        var equaliser = await ShowEqualiserAsync(ShowWindow());
        PlayTrack(tracks, "Lost");
        UiWaitUntil(() => Said(equaliser) is not null, "it says so");
        Assert.Equal("This track has its own preset, “Gone”, which was not found.", Said(equaliser));
        Assert.All(Gains(equaliser), gain => Assert.Equal(0, gain));

        _presets.Save("Gone", new EqualiserCurve(-9, new double[10]));
        UiWaitUntil(() => PreAmp(equaliser).Value == -9, "it is there");
        Assert.Equal("This track has its own preset, “Gone”.", Said(equaliser));
    }

    [AvaloniaFact]
    public async Task The_curve_that_is_saved_is_the_one_shown_when_the_user_asked_also_when_another_track_starts()
    {
        var tracks = await AddTracksAsync();
        _settings.Set(EqualiserSettings.Preset, "Rock");
        var equaliser = await ShowEqualiserAsync(ShowWindow());
        PlayTrack(tracks, "Plain", "Own");
        var dialog = OpenSave(equaliser);
        Next("Own");
        UiWaitUntil(() => PreAmp(equaliser).Value == -6, "it shows the next Track's");

        SaveAs(dialog, "Copy");

        UiWaitUntil(() => Shown(equaliser) == "Copy", "it is chosen");
        Assert.Equal(EqualiserPresets.BuiltIn.Single(p => p.Name == "Rock").Curve, _presets.All.Find("Copy")!.Curve);
    }

    [AvaloniaFact]
    public async Task A_slider_that_another_track_moves_opens_no_tooltip()
    {
        var tracks = await AddTracksAsync();
        var equaliser = await ShowEqualiserAsync(ShowWindow());
        PreAmp(equaliser).Focus();
        PlayTrack(tracks, "Own");
        UiWaitUntil(() => PreAmp(equaliser).Value == -6, "it shows the Track's");

        Assert.True(PreAmp(equaliser).IsFocused);
        Assert.False(ToolTip.GetIsOpen(PreAmp(equaliser)));
    }

    [AvaloniaTheory]
    [InlineData("""{ "player.equaliser.on": true, "player.equaliser.preset": "Rock" }""", "Rock", 5.9)]
    [InlineData("""{ "player.equaliser.on": true, "player.equaliser.manual": { "preAmp": 0, "gains": [3, 0, 0, 0, 0, 0, 0, 0, 0, 0] } }""", "Manual", 3)]
    public async Task Settings_from_before_there_was_a_choice_by_genre_load_with_the_same_choice(string json, string label, double first)
    {
        _settings.Dispose();
        Directory.CreateDirectory(SettingsFolder);
        File.WriteAllText(Path.Combine(SettingsFolder, "preferences.json"), json);
        ReopenSettings();

        var equaliser = await ShowEqualiserAsync(ShowWindow());
        Assert.Equal((label, first), (Shown(equaliser), Gains(equaliser).First()));
    }
}
