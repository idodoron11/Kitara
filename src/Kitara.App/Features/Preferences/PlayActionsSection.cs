using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Kitara.App.Commands;
using Kitara.App.Features.NowPlaying;
using Kitara.App.Localisation;
using Kitara.Settings;

namespace Kitara.App.Features.Preferences;

/// <summary>
/// Now Playing, at the top: what double-clicking a <b>Track</b> does, what Play Now plays, and the
/// warning about duplicates. A change applies at once.
/// </summary>
/// <param name="commands">Says which double-click actions work: those whose <b>Command</b> has a handler.</param>
public sealed class PlayActionsSection(CommandDispatcher commands) : PreferencesSection(PreferencesTab.NowPlaying)
{
    private static readonly (PlayNowAction Action, string Name)[] PlayNowChoices =
    [
        (PlayNowAction.PlaySelected, "PlayNowSelected"),
        (PlayNowAction.PlayAlbum, "PlayNowAlbum"),
        (PlayNowAction.PlayAll, "PlayNowAll"),
        (PlayNowAction.QueueNextAndPlay, "PlayNowQueueNext"),
    ];

    public override Control Build(PreferencesEdit edit)
    {
        ArgumentNullException.ThrowIfNull(edit);

        DoubleClickAction[] actions = [.. Enum.GetValues<DoubleClickAction>().Where(action => commands.IsVisible(PlayActions.CommandOf(action)))];
        var whenStopped = Picker(edit, PlayActionSettings.DoubleClickWhenStopped, actions, NameOf, edit.Get(PlayActionSettings.DoubleClickWhenStopped), "DoubleClickWhenStopped", minWidth: 120);
        var whenPlaying = Picker(edit, PlayActionSettings.DoubleClickWhenPlaying, actions, NameOf, edit.Get(PlayActionSettings.DoubleClickWhenPlaying), "DoubleClickWhenPlaying", minWidth: 120);

        // Beside the pickers while it matters: only something that plays has a next.
        var note = new TextBlock { Name = "QueueNextNote", Text = Strings.QueueNextNote, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16, 0, 0, 0) };
        void ShowNote() => note.IsVisible = edit.Get(PlayActionSettings.DoubleClickWhenPlaying) == DoubleClickAction.QueueNext;
        whenPlaying.SelectionChanged += (_, _) => ShowNote();
        ShowNote();
        Grid.SetColumn(note, 1);

        var playNow = new StackPanel { Spacing = 2, Margin = Indent };
        foreach (var (action, name) in PlayNowChoices)
        {
            var choice = new RadioButton { Name = name, Content = Wrapped(TextOf(action)), GroupName = "PlayNowAction", IsChecked = edit.Get(PlayActionSettings.PlayNow) == action };
            choice.IsCheckedChanged += (_, _) =>
            {
                if (choice.IsChecked == true) edit.Set(PlayActionSettings.PlayNow, action);
            };
            playNow.Children.Add(choice);
        }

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
                new Grid
                {
                    Margin = Indent,
                    ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) },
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
                playNow,
                warn,
            },
        };
    }

    private static Thickness Indent => new(16, 0, 0, 0);

    private static TextBlock Wrapped(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    private static string NameOf(DoubleClickAction action) => action switch
    {
        DoubleClickAction.QueueNext => Strings.DoubleClickQueueNext,
        DoubleClickAction.QueueLast => Strings.DoubleClickQueueLast,
        DoubleClickAction.PlayShuffled => Strings.DoubleClickPlayShuffled,
        _ => Strings.DoubleClickPlayNow,
    };

    private static string TextOf(PlayNowAction action) => action switch
    {
        PlayNowAction.PlaySelected => Strings.PlayNowSelected,
        PlayNowAction.PlayAlbum => Strings.PlayNowAlbum,
        PlayNowAction.QueueNextAndPlay => Strings.PlayNowQueueNext,
        _ => Strings.PlayNowAll,
    };
}
