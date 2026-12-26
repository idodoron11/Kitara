using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Kitara.App.Commands;
using Kitara.App.Controls.TrackList;
using Kitara.App.Features.NowPlaying;
using Kitara.App.Features.Startup;
using Kitara.App.Localisation;
using Kitara.Settings;

namespace Kitara.App.Features.Preferences;

/// <summary>
/// Now Playing: what double-clicking a <b>Track</b> does, what Play Now plays, the warning about
/// duplicates, whether each start begins with an empty <b>Now Playing list</b>, how many <b>Played
/// entries</b> stay in it, whether playback follows the cursor, and how the playing <b>Track</b> is set
/// off. A change applies at once, the one about each start at the next.
/// </summary>
/// <param name="commands">Says which double-click actions work: those whose <b>Command</b> has a handler.</param>
public sealed class NowPlayingSection(CommandDispatcher commands) : PreferencesSection(PreferencesTab.NowPlaying)
{
    private static readonly (PlayNowAction Action, string Name)[] PlayNowChoices =
    [
        (PlayNowAction.PlaySelected, "PlayNowSelected"),
        (PlayNowAction.PlayAlbum, "PlayNowAlbum"),
        (PlayNowAction.PlayAll, "PlayNowAll"),
        (PlayNowAction.QueueNextAndPlay, "PlayNowQueueNext"),
    ];

    private const int ProposedKept = 5;
    private const int MostKept = 9_999;

    public override Control Build(PreferencesEdit edit)
    {
        ArgumentNullException.ThrowIfNull(edit);

        DoubleClickAction[] actions = [.. Enum.GetValues<DoubleClickAction>().Where(action => commands.IsVisible(PlayActions.CommandOf(action)))];
        var whenStopped = Picker(edit, PlayActionSettings.DoubleClickWhenStopped, actions, NameOf, edit.Get(PlayActionSettings.DoubleClickWhenStopped), "DoubleClickWhenStopped", minWidth: 120);
        var whenPlaying = Picker(edit, PlayActionSettings.DoubleClickWhenPlaying, actions, NameOf, edit.Get(PlayActionSettings.DoubleClickWhenPlaying), "DoubleClickWhenPlaying", minWidth: 120);

        // Beside the pickers, or under them when their texts are long.
        var note = new TextBlock { Name = "QueueNextNote", Text = Strings.QueueNextNote, TextWrapping = TextWrapping.Wrap, Width = 300 };
        void ShowNote() => note.IsVisible = edit.Get(PlayActionSettings.DoubleClickWhenPlaying) == DoubleClickAction.QueueNext;
        whenPlaying.SelectionChanged += (_, _) => ShowNote();
        ShowNote();

        // Unticked also after "Do not ask again", whichever answer that kept; ticking and unticking it forgets the answer.
        var warn = new CheckBox { Name = "WarnAboutDuplicates", Content = Wrapped(Strings.WarnAboutDuplicates), IsChecked = edit.Get(PlayActionSettings.Duplicates) == DuplicateWarning.Ask };
        warn.IsCheckedChanged += (_, _) => edit.Set(PlayActionSettings.Duplicates, warn.IsChecked == true ? DuplicateWarning.Ask : DuplicateWarning.AddAll);

        return new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = Strings.PlayingTracksListHeader, FontWeight = FontWeight.SemiBold },
                Wrapped(Strings.DoubleClickLabel),
                new WrapPanel
                {
                    Margin = Indent,
                    ItemSpacing = 16,
                    LineSpacing = 8,
                    Children =
                    {
                        new StackPanel
                        {
                            Spacing = 8,
                            Children = { LabelledRow(Strings.DoubleClickWhenStoppedLabel, whenStopped), LabelledRow(Strings.DoubleClickWhenPlayingLabel, whenPlaying) },
                        },
                        note,
                    },
                },
                Wrapped(Strings.PlayNowActionLabel),
                Radios(edit, PlayActionSettings.PlayNow, PlayNowChoices, TextOf, "PlayNowAction"),
                warn,
                Check(edit, StartAndCloseSettings.ClearListOnRestart, Strings.ClearListOnRestart, "ClearListOnRestart"),
                KeepPlayed(edit),
                new TextBlock { Text = Strings.PlaybackHeader, FontWeight = FontWeight.SemiBold },
                Check(edit, NowPlayingSettings.FollowCursor, Strings.PlaybackFollowsCursor, "FollowCursor"),
                Wrapped(Strings.HighlightInPlayingTracksLabel),
                Radios(edit, NowPlayingSettings.HighlightInPlayingTracks, HighlightChoices("PlayingTracks"), TextOf, "PlayingTracksHighlight"),
                Wrapped(Strings.HighlightInMainPanelLabel),
                Radios(edit, NowPlayingSettings.HighlightInMainPanel, HighlightChoices("MainPanel"), TextOf, "MainPanelHighlight"),
            },
        };
    }

    /// <summary>A check box with the number it is about; the number is kept, but has no effect, while it is not ticked.</summary>
    private static WrapPanel KeepPlayed(PreferencesEdit edit)
    {
        var kept = edit.Get(NowPlayingSettings.KeepPlayed);
        var check = new CheckBox { Name = "KeepPlayed", Content = Wrapped(Strings.KeepPlayedTracks), IsChecked = kept > 0 };
        var number = new NumericUpDown
        {
            Name = "KeepPlayedCount",
            Minimum = 1,
            Maximum = MostKept,
            Value = kept > 0 ? Math.Min(kept, MostKept) : ProposedKept,
            Increment = 1,
            ParsingNumberStyle = NumberStyles.None, // digits only
            FormatString = "0",
            MinWidth = 110,
            IsEnabled = kept > 0,
        };
        AutomationProperties.SetName(number, Strings.KeepPlayedTracks);
        void Store() => edit.Set(NowPlayingSettings.KeepPlayed, check.IsChecked == true ? (int)(number.Value ?? ProposedKept) : 0);
        check.IsCheckedChanged += (_, _) =>
        {
            number.IsEnabled = check.IsChecked == true;
            Store();
        };
        number.ValueChanged += (_, _) => Store();
        return new WrapPanel
        {
            ItemSpacing = 8,
            LineSpacing = 4,
            Children = { check, number, new TextBlock { Text = Strings.KeepPlayedTracksUnit, VerticalAlignment = VerticalAlignment.Center } },
        };
    }

    private static StackPanel Radios<T>(PreferencesEdit edit, Setting<T> setting, IEnumerable<(T Value, string Name)> choices, Func<T, string> textOf, string group)
    {
        var panel = new StackPanel { Spacing = 2, Margin = Indent };
        foreach (var (value, name) in choices)
        {
            var choice = new RadioButton { Name = name, Content = Wrapped(textOf(value)), GroupName = group, IsChecked = EqualityComparer<T>.Default.Equals(edit.Get(setting), value) };
            choice.IsCheckedChanged += (_, _) =>
            {
                if (choice.IsChecked == true) edit.Set(setting, value);
            };
            panel.Children.Add(choice);
        }

        return panel;
    }

    private static IEnumerable<(PlayingHighlight, string)> HighlightChoices(string panel) =>
        Enum.GetValues<PlayingHighlight>().Select(highlight => (highlight, $"{panel}Highlight{highlight}"));

    private static Thickness Indent => new(16, 0, 0, 0);

    private static TextBlock Wrapped(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    private static string NameOf(DoubleClickAction action) => action switch
    {
        DoubleClickAction.QueueNext => Strings.DoubleClickQueueNext,
        DoubleClickAction.QueueLast => Strings.DoubleClickQueueLast,
        DoubleClickAction.PlayShuffled => Strings.DoubleClickPlayShuffled,
        _ => Strings.DoubleClickPlayNow,
    };

    private static string TextOf(PlayingHighlight highlight) => highlight switch
    {
        PlayingHighlight.SelectRow => Strings.HighlightSelectTrack,
        PlayingHighlight.ColourText => Strings.HighlightColourText,
        _ => Strings.HighlightNone,
    };

    private static string TextOf(PlayNowAction action) => action switch
    {
        PlayNowAction.PlaySelected => Strings.PlayNowSelected,
        PlayNowAction.PlayAlbum => Strings.PlayNowAlbum,
        PlayNowAction.QueueNextAndPlay => Strings.PlayNowQueueNext,
        _ => Strings.PlayNowAll,
    };
}
