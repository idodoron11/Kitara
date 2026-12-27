using Kitara.Library;

namespace Kitara.Playback.Tests;

// The Skip list while shuffled.
public sealed partial class ShuffleTests
{
    private Task ToggleSkipAsync(params string[] titles)
    {
        _nowPlaying.ToggleSkip([.. _nowPlaying.Current.Entries.Where(entry => titles.Contains(TitleOf(entry))).Select(entry => entry.Id)]);
        return SettleAsync();
    }

    private string[] Upcoming => [.. _nowPlaying.Current.Upcoming.Select(entry => TitleOf(entry)!)];

    [Theory]
    [InlineData(ShuffleBy.Track, ShuffleMode.Random)]
    [InlineData(ShuffleBy.Album, ShuffleMode.Random)]
    [InlineData(ShuffleBy.Track, ShuffleMode.HigherRated)]
    [InlineData(ShuffleBy.Album, ShuffleMode.HigherRated)]
    [InlineData(ShuffleBy.Track, ShuffleMode.RecentlyAdded)]
    [InlineData(ShuffleBy.Track, ShuffleMode.Artist)]
    public async Task Skipped_entries_do_not_play_in_any_mode_and_the_others_play_once_each_round(ShuffleBy by, ShuffleMode mode)
    {
        await AddAsync(Albums);
        _nowPlaying.SetShuffleSettings(new ShuffleSettings(by, Mode: mode));
        await _nowPlaying.PlayNowAsync(Tracks(Albums), 0);
        await ToggleSkipAsync("A2", "C1", "D3");
        await ShuffleAsync();
        await ToggleSkipAsync("B1", "B2", "B3");
        string[] left = ["A3", "C2", "C3", "D1", "D2"];

        var upcoming = Upcoming;
        Assert.Equal(left, upcoming.Order());
        Assert.Equal(upcoming, await PlayOnAsync());

        for (var i = upcoming.Length - 2; i >= 0; i--) Assert.Equal(upcoming[i], await PreviousAsync());
        Assert.Equal("A1", await PreviousAsync());

        _nowPlaying.SetRepeat(RepeatMode.All);
        await PlayOnAsync(left.Length);
        for (var round = 0; round < 10; round++)
        {
            var last = Playing;
            var played = await PlayOnAsync(left.Length + 1);
            Assert.Equal(["A1", .. left], played.Order());
            if (by == ShuffleBy.Track) Assert.NotEqual(last, played[0]); // also when a skipped one would have come first
        }
    }

    [Fact]
    public async Task Previous_passes_over_what_was_skipped_after_it_played()
    {
        await AddAsync(Ten);
        await _nowPlaying.PlayNowAsync(Tracks(Ten), 0);
        await ShuffleAsync();
        var played = await PlayOnAsync(3);
        var rest = Upcoming;
        await ToggleSkipAsync(played[1]);

        Assert.Equal(played[0], await PreviousAsync());

        Assert.Equal([played[2], .. rest], Upcoming);
        await ToggleSkipAsync(played[1]); // it plays where it was
        Assert.Equal([played[1], played[2], .. rest], Upcoming);
    }

    [Fact]
    public async Task What_was_passed_over_and_is_taken_off_the_skip_list_plays_after_all_others_of_the_round()
    {
        await AddAsync(Ten);
        await _nowPlaying.PlayNowAsync(Tracks(Ten), 0);
        await ShuffleAsync();
        var order = Upcoming;
        await ToggleSkipAsync(order[0], order[4]);
        Assert.Equal([order[1], order[2]], await PlayOnAsync(2));

        await ToggleSkipAsync(order[0], order[4]);

        Assert.Equal([.. order[3..], order[0]], Upcoming); // the other keeps its place
    }

    [Fact]
    public async Task What_is_taken_off_the_skip_list_in_a_later_round_still_plays_in_it()
    {
        await AddAsync(Ten);
        await _nowPlaying.PlayNowAsync(Tracks(Ten), 0);
        await ShuffleAsync();
        await ToggleSkipAsync("B1", "C1");
        _nowPlaying.SetRepeat(RepeatMode.All);
        await SettleAsync();
        await PlayOnAsync(9); // two of the next round

        await ToggleSkipAsync("B1", "C1");

        Assert.Equal(["B1", "C1"], Upcoming[^2..].Order());
    }

    [Fact]
    public async Task Repeat_all_with_one_or_nothing_left_to_play()
    {
        await AddAsync("A1", "B1", "C1");
        await _nowPlaying.PlayNowAsync(Tracks("A1", "B1", "C1"), 0);
        await ShuffleAsync();
        _nowPlaying.SetRepeat(RepeatMode.All);
        await ToggleSkipAsync("B1", "C1");
        Assert.Equal(["A1", "A1", "A1"], await PlayOnAsync(3));

        await ToggleSkipAsync("A1");
        Assert.Null(_nowPlaying.Current.Next);
        Assert.Equal("A1", await NextAsync());
        await ToggleSkipAsync("B1");
        Assert.Equal(["B1", "B1"], await PlayOnAsync(2));
    }

    [Fact]
    public async Task A_queued_entry_that_is_skipped_plays_after_all_others_once_it_is_taken_off()
    {
        await AddAsync(Ten);
        await _nowPlaying.PlayNowAsync(Tracks(Ten[..6]), 0);
        await ShuffleAsync();
        var order = Upcoming;
        await _nowPlaying.QueueNextAsync(Tracks("G1", "H1"));

        await ToggleSkipAsync("G1");
        Assert.Equal(["H1"], _nowPlaying.Current.Queued.Select(TitleOf));
        Assert.Equal(["H1", .. order], Upcoming);

        await ToggleSkipAsync("G1");
        Assert.Equal(["H1", .. order, "G1"], Upcoming);
    }

    [Fact]
    public async Task A_skipped_entry_chosen_while_shuffled_plays_and_leaves_the_skip_list()
    {
        await AddAsync(Ten);
        await _nowPlaying.PlayNowAsync(Tracks(Ten), 0);
        await ShuffleAsync();
        await ToggleSkipAsync("B1", "C1");

        _nowPlaying.PlayEntry(_nowPlaying.Current.Entries[1].Id);
        await SettleAsync();

        Assert.Equal("B1", Playing);
        Assert.Equal(["C1"], _nowPlaying.Current.Entries.Where(entry => _nowPlaying.Current.Skipped.Contains(entry.Id)).Select(TitleOf));
        Assert.Equal(Ten[3..], Upcoming.Order());
    }

    [Fact]
    public async Task Album_jumps_pass_over_skipped_entries_while_shuffled()
    {
        await AddAsync(Albums);
        _nowPlaying.SetShuffleSettings(new ShuffleSettings(ShuffleBy.Album));
        await _nowPlaying.PlayNowAsync(Tracks(Albums), 1); // A2
        await ToggleSkipAsync("A1", "B1", "C1", "D1");
        await ShuffleAsync();

        _nowPlaying.NextAlbum();
        await SettleAsync();
        Assert.Equal('2', Playing![1]);
        Assert.NotEqual('A', Playing[0]);
        _nowPlaying.PreviousAlbum();
        await SettleAsync();

        Assert.Equal("A2", Playing);
    }
}
