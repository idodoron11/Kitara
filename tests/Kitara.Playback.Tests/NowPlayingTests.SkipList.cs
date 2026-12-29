using Kitara.Library;

namespace Kitara.Playback.Tests;

// The Skip list in list order: every way of moving on passes over it.
public sealed partial class NowPlayingTests
{
    /// <summary>Waits until everything asked before has run.</summary>
    private Task SettleAsync() => _nowPlaying.QueueLastAsync([]);

    /// <summary>Runs <paramref name="command"/> and gives the title it started, if it started one.</summary>
    private async Task<string[]> StartsAsync(Action command)
    {
        var before = _nowPlaying.Current.Playing;
        command();
        await SettleAsync();
        return ReferenceEquals(before, _nowPlaying.Current.Playing) ? [] : [Title(_nowPlaying.Current)!];
    }

    /// <summary>Toggles the Entries at the given places.</summary>
    private Task ToggleSkipAsync(params int[] places)
    {
        _nowPlaying.ToggleSkip([.. places.Select(IdOf)]);
        return SettleAsync();
    }

    private string SkippedTitles => string.Join(" ", TitlesOf(_nowPlaying.Current.Entries.Where(entry => _nowPlaying.Current.Skipped.Contains(entry.Id))));

    [Fact]
    public async Task Skipped_entries_stay_in_the_list_but_next_and_previous_pass_over_them()
    {
        await _nowPlaying.PlayNowAsync(await AddTracksAsync("A", "B", "C", "D", "E"), 0);
        var entries = _nowPlaying.Current.Entries;

        await ToggleSkipAsync(1, 3);

        var now = _nowPlaying.Current;
        Assert.Same(entries, now.Entries);
        Assert.Equal("B D", SkippedTitles);
        Assert.Equal(["C", "E"], TitlesOf(now.Upcoming));
        Assert.Equal(entries[2], now.Next);
        Assert.Equal(ListChangeKind.Replace, now.LastChange!.Kind); // nothing to undo
        Assert.Equal(["C"], await StartsAsync(_nowPlaying.Next));
        Assert.Equal(["E"], await StartsAsync(_nowPlaying.Next));
        Assert.Equal(["C"], await StartsAsync(_nowPlaying.Previous));
        Assert.Equal(["A"], await StartsAsync(_nowPlaying.Previous));

        await ToggleSkipAsync(1);
        Assert.Equal("D", SkippedTitles);
        Assert.Equal(["B"], await StartsAsync(_nowPlaying.Next));
    }

    [Fact]
    public async Task Previous_does_nothing_when_all_before_are_skipped()
    {
        await _nowPlaying.PlayNowAsync(await AddTracksAsync("A", "B", "C"), 2);
        await ToggleSkipAsync(0, 1);

        Assert.Empty(await StartsAsync(_nowPlaying.Previous));
        Assert.Equal("C", Title(_nowPlaying.Current));
    }

    [Fact]
    public async Task Each_entry_is_put_on_the_skip_list_or_taken_off_on_its_own()
    {
        await _nowPlaying.PlayNowAsync(await AddTracksAsync("A", "B", "C", "D"), 0);
        await ToggleSkipAsync(1, 2);

        _nowPlaying.ToggleSkip([IdOf(2), IdOf(3), new EntryId(long.MaxValue)]); // the last is not in the list
        await SettleAsync();

        Assert.Equal("B D", SkippedTitles);
        Assert.Equal(2, _nowPlaying.Current.Skipped.Count);
    }

    [Fact]
    public async Task When_a_track_ends_the_skipped_ones_after_it_do_not_play()
    {
        await _nowPlaying.PlayNowAsync(await AddTracksAsync("A", "B", "C", "D"), 0);
        await ToggleSkipAsync(1, 3);

        PlayOut(_nowPlaying, () => _nowPlaying.Current.State == PlayerState.Stopped, "the list has played");

        Assert.Equal(["A", "C"], Started());
    }

    [Fact]
    public async Task Repeating_a_list_goes_round_what_is_not_skipped_and_stops_when_all_is()
    {
        await _nowPlaying.PlayNowAsync(await AddTracksAsync("A", "B", "C"), 1);
        _nowPlaying.SetRepeat(RepeatMode.All);
        await ToggleSkipAsync(0, 2);
        Assert.Equal(IdOf(1), _nowPlaying.Current.Next!.Id); // the only one left

        await ToggleSkipAsync(1);
        Assert.Null(_nowPlaying.Current.Next);
        Assert.Empty(_nowPlaying.Current.Upcoming);
        Assert.Empty(await StartsAsync(_nowPlaying.Next));
        Assert.Equal(PlayerState.Playing, _nowPlaying.Current.State);

        PlayOut(_nowPlaying, () => _nowPlaying.Current.State == PlayerState.Stopped, "the playing track has ended");
        Assert.Equal(["B"], Started());
        Assert.Equal("A B C", SkippedTitles);

        // The current Entry is what Play plays.
        Assert.Equal(["B"], await StartsAsync(_nowPlaying.Play));
        Assert.Equal("A B C", SkippedTitles);
    }

    [Fact]
    public async Task Repeat_one_repeats_the_playing_entry_also_when_it_is_skipped()
    {
        await _nowPlaying.PlayNowAsync(await AddTracksAsync("A", "B"), 0);
        _nowPlaying.SetRepeat(RepeatMode.One);
        await ToggleSkipAsync(0);

        Assert.Equal(IdOf(0), _nowPlaying.Current.Next!.Id);
        Assert.Equal(["B"], await StartsAsync(_nowPlaying.Next));
        Assert.Empty(await StartsAsync(_nowPlaying.Previous));
    }

    [Fact]
    public async Task Album_jumps_pass_over_skipped_entries()
    {
        var tracks = await AddAlbumsAsync("A1", "A2", "B1", "C1", "C2", "D1");
        await PlayListAsync(tracks, ["A1", "A2", "B1", "C1", "C2", "D1"], 0);
        await ToggleSkipAsync(2, 3);
        Assert.Equal(["C2"], await StartsAsync(_nowPlaying.NextAlbum));

        await ToggleSkipAsync(0);
        Assert.Equal(["A2"], await StartsAsync(_nowPlaying.PreviousAlbum)); // the first of the album that is not skipped

        await ToggleSkipAsync(4, 5);
        Assert.Empty(await StartsAsync(_nowPlaying.NextAlbum));
    }

    [Fact]
    public async Task A_skipped_entry_leaves_the_queue_but_not_its_place()
    {
        var tracks = await AddTracksAsync("A", "B", "C", "D", "E");
        await _nowPlaying.PlayNowAsync(tracks.Take(2).ToArray(), 0);
        await _nowPlaying.QueueNextAsync([tracks[2], tracks[3]]);

        await ToggleSkipAsync(1); // C

        Assert.Equal(["D"], TitlesOf(_nowPlaying.Current.Queued));
        Assert.Equal(["A", "C", "D", "B"], ListTitles);
        await _nowPlaying.QueueNextAsync([tracks[4]]);
        Assert.Equal(["D", "E", "B"], TitlesOf(_nowPlaying.Current.Upcoming));

        await ToggleSkipAsync(2, 3); // D and E, all that is queued
        Assert.Empty(_nowPlaying.Current.Queued);
        await ToggleSkipAsync(1, 2, 3);
        Assert.Equal(["C", "D", "E", "B"], TitlesOf(_nowPlaying.Current.Upcoming));
        Assert.Empty(_nowPlaying.Current.Queued);
    }

    [Fact]
    public async Task A_queued_entry_skipped_while_it_plays_is_not_queued_again_by_going_back()
    {
        var tracks = await AddTracksAsync("A", "B", "C");
        await _nowPlaying.PlayNowAsync([tracks[0], tracks[1]], 0);
        await _nowPlaying.QueueNextAsync([tracks[2]]);
        Assert.Equal(["C"], await StartsAsync(_nowPlaying.Next));
        await ToggleSkipAsync(1);

        Assert.Equal(["A"], await StartsAsync(_nowPlaying.Previous));

        Assert.Empty(_nowPlaying.Current.Queued);
        Assert.Equal(["B"], TitlesOf(_nowPlaying.Current.Upcoming));
    }

    [Fact]
    public async Task The_rest_of_the_playing_album_is_queued_without_its_skipped_entries()
    {
        var tracks = await AddAlbumsAsync("A1", "A2", "A3", "B1", "C1");
        await PlayListAsync(tracks, ["A1", "A2", "A3", "B1"], 0);
        await ToggleSkipAsync(1);

        await _nowPlaying.QueueAlbumNextAsync(tracks["C1"]);

        Assert.Equal(["A3", "C1"], TitlesOf(_nowPlaying.Current.Queued));
        Assert.Equal(["A3", "C1", "B1"], TitlesOf(_nowPlaying.Current.Upcoming));
    }

    [Fact]
    public async Task A_skipped_entry_the_user_starts_plays_and_leaves_the_skip_list()
    {
        await _nowPlaying.PlayNowAsync(await AddTracksAsync("A", "B", "C", "D"), 1);
        await ToggleSkipAsync(0, 2, 3);

        Assert.Equal(["C"], await StartsAsync(() => _nowPlaying.PlayEntry(IdOf(2))));
        Assert.Equal("A D", SkippedTitles);
        Assert.Equal(["A"], await StartsAsync(() => _nowPlaying.PlayEntry(IdOf(0))));
        Assert.Equal("D", SkippedTitles);
    }

    [Fact]
    public async Task A_skipped_entry_the_user_starts_that_cannot_play_stays_skipped_and_the_next_not_skipped_plays()
    {
        var tracks = await AddTracksAsync("A", "B", "C", "D");
        File.Delete(Path.Combine(_music, "B.mp3"));
        await _nowPlaying.PlayNowAsync(tracks, 0);
        await ToggleSkipAsync(1, 2);

        Assert.Equal(["D"], await StartsAsync(() => _nowPlaying.PlayEntry(IdOf(1))));

        Assert.Equal("B C", SkippedTitles);
    }

    [Fact]
    public async Task Playback_stops_before_a_skipped_entry_it_should_stop_after()
    {
        await _nowPlaying.PlayNowAsync(await AddTracksAsync("A", "B", "C"), 0);
        _nowPlaying.SetStopAfter(IdOf(1));
        await ToggleSkipAsync(1);

        PlayOut(_nowPlaying, () => _nowPlaying.Current.State == PlayerState.Stopped, "playback has stopped");

        Assert.Equal(["A"], Started());
        Assert.Null(_nowPlaying.Current.StopAfter);
        Assert.Equal(["C"], await StartsAsync(_nowPlaying.Play));
    }

    [Fact]
    public async Task Playback_does_not_follow_the_cursor_to_a_skipped_entry()
    {
        var tracks = await AddTracksAsync("A", "B", "C", "D");
        await _nowPlaying.PlayNowAsync([.. tracks, tracks[2]], 0);
        await ToggleSkipAsync(2);

        _nowPlaying.FollowCursor(tracks[2]);
        await SettleAsync();
        Assert.Equal(IdOf(4), _nowPlaying.Current.Next!.Id); // the same Track, not skipped

        await ToggleSkipAsync(4);
        Assert.Equal(IdOf(1), _nowPlaying.Current.Next!.Id);
        Assert.Equal(5, _nowPlaying.Current.Entries.Count);
    }

    [Fact]
    public async Task A_new_list_has_nothing_skipped_also_from_a_jump_to_random()
    {
        var tracks = await AddTracksAsync("A", "B", "C");
        await _nowPlaying.PlayNowAsync(tracks, 0);
        await ToggleSkipAsync(1, 2);
        await _nowPlaying.PlayRandomAsync(tracks);
        Assert.Empty(_nowPlaying.Current.Skipped);
        await ToggleSkipAsync(0);

        await _nowPlaying.PlayNowAsync(tracks, 0);

        Assert.Empty(_nowPlaying.Current.Skipped);
        Assert.Equal(["B", "C"], TitlesOf(_nowPlaying.Current.Upcoming));
    }
}
