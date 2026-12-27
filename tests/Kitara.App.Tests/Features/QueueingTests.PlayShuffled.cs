using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Kitara.App.Features.NowPlaying;
using Kitara.Playback;

namespace Kitara.App.Tests.Features;

// Play Shuffled from the track list, and the whole Library shuffled.
public sealed partial class QueueingTests
{
    private static readonly string[] All = ["A1", "A2", "B1", "B2", "Loose"];

    private string[] ListPlayed => [.. _nowPlaying.Current.Entries.Select(entry => Path.GetFileNameWithoutExtension(entry.Path))];

    /// <summary>Waits until the whole view plays from its new order's first, and gives that order.</summary>
    private string[] WaitForShuffled(NowPlayingSnapshot before)
    {
        UiWaitUntil(
            () => _nowPlaying.Current is { State: PlayerState.Playing } now && now.Entries != before.Entries && now.Playing!.Entry == now.Entries[0],
            "a new list plays from its first");
        Assert.Equal(All, ListPlayed.Order());
        Assert.False(_nowPlaying.Current.IsShuffled);
        return ListPlayed;
    }

    [AvaloniaFact]
    public async Task Play_shuffled_in_the_context_menu_shuffles_the_view_with_the_clicked_track_first()
    {
        await FillAsync();
        var orders = new HashSet<string>();
        for (var i = 0; i < 6; i++)
        {
            var before = _nowPlaying.Current;
            Click(3, button: MouseButton.Right);
            Choose("Play Shuffled");
            var order = WaitForShuffled(before);
            Assert.Equal("B2", order[0]);
            orders.Add(string.Join(" ", order));
        }

        Assert.True(orders.Count > 1);
    }

    [AvaloniaFact]
    public async Task With_several_selected_play_shuffled_begins_with_the_one_clicked_last()
    {
        await FillAsync();
        Click(0);
        Click(4, Command);
        Click(2, Command);

        await _window.Commands.RunAsync("PlaybackPlayAllInPanelShuffled");

        Assert.Equal("B1", WaitForShuffled(NowPlayingSnapshot.Empty)[0]);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Double_click_plays_shuffled_when_its_preference_says_so(bool whilePlaying)
    {
        await FillAsync();
        if (whilePlaying) await _nowPlaying.PlayNowAsync(_list.Rows!.Tracks, 0);
        _settings.Set(whilePlaying ? PlayActionSettings.DoubleClickWhenPlaying : PlayActionSettings.DoubleClickWhenStopped, DoubleClickAction.PlayShuffled);
        var before = _nowPlaying.Current;

        DoubleClick(1);

        Assert.Equal("A2", WaitForShuffled(before)[0]);
    }

    [AvaloniaFact]
    public async Task Play_all_shuffled_plays_the_library_from_a_random_track_whatever_is_selected()
    {
        await FillAsync();
        Click(1);
        var starts = new HashSet<string>();
        for (var i = 0; i < 12; i++)
        {
            var before = _nowPlaying.Current;
            await _window.Commands.RunAsync("PlaybackPlayAllShuffled");
            Dispatcher.UIThread.RunJobs();
            starts.Add(WaitForShuffled(before)[0]);
        }

        Assert.True(starts.Count > 1);
    }
}
