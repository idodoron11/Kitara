using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.App.Features.Messages;
using Kitara.App.Features.NowPlaying;
using Kitara.Fields;
using Kitara.Playback;

namespace Kitara.App.Tests.Features;

// Play Now, double-click and the question about duplicates, as the user's Preferences say.
public sealed partial class QueueingTests
{
    private void DoubleClick(int row, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        Click(row, modifiers);
        Click(row, modifiers);
    }

    private void PressPlayNow()
    {
        _window.KeyPress(Key.Enter, RawInputModifiers.Alt, PhysicalKey.Enter, null);
        _window.KeyRelease(Key.Enter, RawInputModifiers.Alt, PhysicalKey.Enter, null);
        Dispatcher.UIThread.RunJobs();
    }

    private void WaitForPlaying(string title, params string[] list)
    {
        WaitForList(list);
        UiWaitUntil(() => _nowPlaying.Current is { State: PlayerState.Playing, Playing: { } playing } && playing.Fields[FieldCode.Title].Text == title, $"{title} plays");
    }

    private MessageDialog WaitForQuestion()
    {
        UiWaitUntil(() => _window.OwnedWindows.OfType<MessageDialog>().Any(), "the question shows");
        Dispatcher.UIThread.RunJobs();
        return _window.OwnedWindows.OfType<MessageDialog>().Single();
    }

    private static T Part<T>(Visual root, string name) where T : Control => root.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static void Answer(MessageDialog question, string button, bool doNotAskAgain = false)
    {
        Part<CheckBox>(question, "OptionBox").IsChecked = doNotAskAgain;
        Part<Button>(question, button).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task Play_now_plays_the_whole_view_from_the_selected_track_or_only_several_selected_tracks()
    {
        await FillAsync();

        PressPlayNow(); // nothing selected: the view from its start
        WaitForPlaying("A1", "A1", "A2", "B1", "B2", "Loose");

        Click(2);
        PressPlayNow();
        WaitForPlaying("B1", "A1", "A2", "B1", "B2", "Loose");

        Click(1);
        Click(3, Command);
        Click(3, button: MouseButton.Right);
        Choose("Play Now");
        WaitForPlaying("A2", "A2", "B2");

        _list.SelectAll();
        PressPlayNow();
        WaitForPlaying("A1", "A1", "A2", "B1", "B2", "Loose");
    }

    [AvaloniaFact]
    public async Task Play_now_can_play_only_the_selected_tracks()
    {
        await FillAsync();
        _settings.Set(PlayActionSettings.PlayNow, PlayNowAction.PlaySelected);
        PressPlayNow(); // nothing selected
        Click(1);
        PressPlayNow();
        WaitForPlaying("A2", "A2");

        Click(3);
        Click(2, Command);
        PressPlayNow();

        WaitForPlaying("B1", "B1", "B2");
    }

    [AvaloniaFact]
    public async Task Play_now_can_play_only_the_album_from_the_selected_track()
    {
        await FillAsync();
        _settings.Set(PlayActionSettings.PlayNow, PlayNowAction.PlayAlbum);

        DoubleClick(3);
        WaitForPlaying("B2", "B1", "B2");

        DoubleClick(4); // on no album
        WaitForPlaying("Loose", "Loose");

        Click(0);
        Click(3, Command);
        PressPlayNow();
        WaitForPlaying("A1", "A1", "B2");
    }

    [AvaloniaFact]
    public async Task Play_now_can_queue_the_selected_tracks_next_and_start_them()
    {
        await FillAsync();
        await _nowPlaying.PlayNowAsync([.. _list.Rows!.Tracks.Take(2)], 0);
        _settings.Set(PlayActionSettings.PlayNow, PlayNowAction.QueueNextAndPlay);

        Click(2);
        Click(3, Command);
        PressPlayNow();

        WaitForPlaying("B1", "A1", "B1", "B2", "A2");
    }

    [AvaloniaFact]
    public async Task Play_album_now_plays_the_whole_album_of_the_first_selected_track()
    {
        await FillAsync();

        Click(3);
        Click(4, Command);
        Click(3, button: MouseButton.Right);
        Choose("Play Album Now");
        WaitForPlaying("B1", "B1", "B2");

        Click(1);
        await _window.Commands.RunAsync("PlaybackPlayAlbumNow");
        WaitForPlaying("A1", "A1", "A2");

        Click(4);
        await _window.Commands.RunAsync("PlaybackPlayAlbumNow"); // on no album
        WaitForPlaying("A1", "A1", "A2");
    }

    [AvaloniaFact]
    public async Task A_double_click_does_what_is_chosen_for_while_playing_and_for_while_not()
    {
        await FillAsync();
        _settings.Set(PlayActionSettings.DoubleClickWhenStopped, DoubleClickAction.QueueLast);
        _settings.Set(PlayActionSettings.DoubleClickWhenPlaying, DoubleClickAction.QueueNext);

        DoubleClick(0);
        WaitForList("A1");
        Assert.Equal(PlayerState.NoFile, _nowPlaying.Current.State);
        DoubleClick(1);
        WaitForList("A1", "A2");

        _nowPlaying.Play();
        WaitForPlaying("A1", "A1", "A2");
        DoubleClick(2);
        WaitForList("A1", "B1", "A2");

        _nowPlaying.Pause();
        UiWaitUntil(() => _nowPlaying.Current.State == PlayerState.Paused, "paused");
        DoubleClick(3); // paused is not playing
        WaitForList("A1", "B1", "A2", "B2");
    }

    [AvaloniaFact]
    public async Task A_double_click_or_enter_on_an_unselected_track_acts_on_it_alone()
    {
        await FillAsync();
        _settings.Set(PlayActionSettings.PlayNow, PlayNowAction.PlaySelected);
        Click(0);

        DoubleClick(2, Command); // the second click takes it out of the selection again
        WaitForPlaying("B1", "B1");
        Assert.Equal([2], Selected);

        _window.KeyPress(Key.Down, Command, PhysicalKey.ArrowDown, null); // moves the focus alone
        _window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        WaitForPlaying("B2", "B2");
        Assert.Equal([3], Selected);
    }

    [AvaloniaFact]
    public async Task A_stored_double_click_action_that_does_not_work_yet_plays_now()
    {
        await FillAsync();
        _settings.Set(PlayActionSettings.DoubleClickWhenStopped, DoubleClickAction.PlayShuffled);

        DoubleClick(1);

        WaitForPlaying("A2", "A1", "A2", "B1", "B2", "Loose");
    }

    [AvaloniaFact]
    public async Task Queueing_tracks_already_in_the_list_asks_whether_to_add_them()
    {
        await FillAsync();
        await _nowPlaying.PlayNowAsync([.. _list.Rows!.Tracks.Take(2)], 0);
        Click(1);
        Click(2, Command);

        _ = _window.Commands.RunAsync("PlaybackPlayLast");
        var question = WaitForQuestion();
        Assert.Equal("Duplicate track detected - do you want to add the track to the playing tracks list?", question.Text);
        Assert.Equal("1 - A2", Part<TextBlock>(question, "DetailsText").Text);
        question.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(_window.OwnedWindows);
        WaitForList("A1", "A2"); // closed: nothing was added

        _ = _window.Commands.RunAsync("PlaybackPlayLast");
        Answer(WaitForQuestion(), "NoButton");
        WaitForList("A1", "A2", "B1");

        _ = _window.Commands.RunAsync("PlaybackPlayNext");
        question = WaitForQuestion();
        Assert.Equal("Duplicate tracks detected - do you want to add the tracks to the playing tracks list?", question.Text);
        _ = _window.Commands.RunAsync("PlaybackPlayNext"); // its Hotkey works over the question, but asks nothing more
        Dispatcher.UIThread.RunJobs();
        Answer(question, "YesButton");
        WaitForList("A1", "A2", "B1", "A2", "B1");
        Assert.Empty(_window.OwnedWindows);
        Assert.Equal(DuplicateWarning.Ask, _settings.Get(PlayActionSettings.Duplicates));
    }

    [AvaloniaFact]
    public async Task Do_not_ask_again_keeps_the_answer()
    {
        await FillAsync();
        await _nowPlaying.PlayNowAsync([.. _list.Rows!.Tracks.Take(2)], 0);
        Click(1);
        Click(2, Command);

        _ = _window.Commands.RunAsync("PlaybackPlayLast");
        Answer(WaitForQuestion(), "NoButton", doNotAskAgain: true);
        WaitForList("A1", "A2", "B1");
        await _window.Commands.RunAsync("PlaybackPlayLast");
        WaitForList("A1", "A2", "B1");

        _settings.Set(PlayActionSettings.Duplicates, DuplicateWarning.Ask);
        _ = _window.Commands.RunAsync("PlaybackPlayLast");
        Answer(WaitForQuestion(), "YesButton", doNotAskAgain: true);
        WaitForList("A1", "A2", "B1", "A2", "B1");
        await _window.Commands.RunAsync("PlaybackPlayNext");
        WaitForList("A1", "A2", "B1", "A2", "B1", "A2", "B1");
        Assert.Empty(_window.OwnedWindows);
    }
}
