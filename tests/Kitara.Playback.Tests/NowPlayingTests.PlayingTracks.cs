using Kitara.Fields;
using Kitara.Library;
using Microsoft.Data.Sqlite;

namespace Kitara.Playback.Tests;

// What the list of playing tracks shows and does: Upcoming entries, starting a chosen Entry, keeping
// only the last played ones, and playback that follows the user's selection.
public sealed partial class NowPlayingTests
{
    private static string[] TitlesOf(IEnumerable<Entry> entries) => [.. entries.Select(entry => Path.GetFileNameWithoutExtension(entry.Path))];

    private string[] ListTitles => TitlesOf(_nowPlaying.Current.Entries);

    private void WaitUntilPlays(string title)
    {
        _recorder.WaitFor(s => Plays(s, title));
        _recorder.Clear();
    }

    [Fact]
    public async Task The_upcoming_entries_are_the_queued_ones_then_the_rest_of_the_list()
    {
        var tracks = await AddTracksAsync("One", "Two", "Three", "Four");
        await _nowPlaying.PlayNowAsync(tracks, 1);
        Assert.Equal(["Three", "Four"], TitlesOf(_nowPlaying.Current.Upcoming));

        await _nowPlaying.QueueNextAsync([tracks[0]]);
        Assert.Equal(["One", "Three", "Four"], TitlesOf(_nowPlaying.Current.Upcoming));

        _nowPlaying.SetRepeat(RepeatMode.All); // they never wrap
        _nowPlaying.Next();
        var playsOne = _recorder.WaitFor(s => Plays(s, "One"));
        Assert.Equal(["Three", "Four"], TitlesOf(playsOne.Upcoming));
    }

    [Fact]
    public async Task At_most_100_upcoming_entries_are_worked_out_and_only_anew_when_they_change()
    {
        var tracks = await AddTracksAsync("One");
        await _nowPlaying.PlayNowAsync([.. Enumerable.Repeat(tracks[0], 150)], 0);
        var before = _nowPlaying.Current;
        Assert.Equal(before.Entries.Skip(1).Take(100), before.Upcoming);

        _nowPlaying.Seek(TimeSpan.FromSeconds(1));

        var moved = _recorder.WaitFor(s => s.Position == TimeSpan.FromSeconds(1));
        Assert.Same(before.Upcoming, moved.Upcoming);
    }

    [Fact]
    public async Task A_chosen_entry_starts_also_when_its_track_is_in_the_list_twice()
    {
        var tracks = await AddTracksAsync("One", "Two");
        await _nowPlaying.PlayNowAsync([tracks[0], tracks[1], tracks[0], tracks[1]], 0);
        _nowPlaying.ToggleStopAfterCurrent();

        _nowPlaying.PlayEntry(IdOf(2));

        var third = _recorder.WaitFor(s => s.Playing?.Entry.Id == IdOf(2) && s.State == PlayerState.Playing);
        Assert.Null(third.StopAfter);
        Assert.Equal(IdOf(3), third.Next!.Id);

        _recorder.Clear();
        _nowPlaying.PlayEntry(IdOf(0));
        var first = _recorder.WaitFor(s => s.Playing?.Entry.Id == IdOf(0) && s.State == PlayerState.Playing);
        Assert.Equal(IdOf(1), first.Next!.Id);
        Assert.Equal(4, first.Entries.Count);

        _nowPlaying.PlayEntry(new EntryId(long.MaxValue)); // not in the list: nothing happens
        _nowPlaying.SetRepeat(RepeatMode.All);
        Assert.Equal(IdOf(0), _recorder.WaitFor(s => s.Repeat == RepeatMode.All).Playing!.Entry.Id);
    }

    [Fact]
    public async Task A_chosen_queued_entry_uses_up_those_before_it()
    {
        var tracks = await AddTracksAsync("One", "Two", "Three", "Four");
        await _nowPlaying.PlayNowAsync([tracks[0]], 0);
        await _nowPlaying.QueueNextAsync([tracks[1], tracks[2], tracks[3]]);

        _nowPlaying.PlayEntry(IdOf(2));

        Assert.Equal(["Four"], TitlesOf(_recorder.WaitFor(s => Plays(s, "Three")).Queued));
    }

    [Fact]
    public async Task Keeping_the_last_10_played_leaves_10_before_the_playing_entry_after_15_tracks()
    {
        var tracks = await AddTracksAsync("One");
        _nowPlaying.SetKeepPlayed(10);
        await _nowPlaying.PlayNowAsync([.. Enumerable.Repeat(tracks[0], 20)], 0);
        var ids = _nowPlaying.Current.Entries.Select(entry => entry.Id).ToArray();

        for (var i = 1; i <= 15; i++)
        {
            _nowPlaying.Next();
            _recorder.WaitFor(s => s.Playing!.Entry.Id == ids[i] && s.State == PlayerState.Playing);
        }

        Assert.Equal(ids[5..], _nowPlaying.Current.Entries.Select(entry => entry.Id));
        Assert.Equal(ids[15], _nowPlaying.Current.Entries[10].Id);
    }

    [Fact]
    public async Task Setting_how_many_to_keep_removes_the_older_ones_at_once_and_0_keeps_all()
    {
        await _nowPlaying.PlayNowAsync(await AddTracksAsync("One", "Two", "Three", "Four", "Five"), 3);
        Assert.Equal(5, ListTitles.Length);

        _nowPlaying.SetStopAfter(IdOf(0));
        _nowPlaying.SetKeepPlayed(1);

        var kept = _recorder.WaitFor(s => s.Entries.Count == 3);
        Assert.Equal(["Three", "Four", "Five"], TitlesOf(kept.Entries));
        Assert.Equal("Four", Title(kept));
        Assert.Null(kept.StopAfter); // its Entry is gone

        _nowPlaying.SetKeepPlayed(0);
        _nowPlaying.Next();
        Assert.Equal(3, _recorder.WaitFor(s => Plays(s, "Five")).Entries.Count);
    }

    [Fact]
    public async Task While_repeat_all_is_on_the_played_entries_all_stay_and_the_older_ones_leave_after_it_is_off()
    {
        await _nowPlaying.PlayNowAsync(await AddTracksAsync("One", "Two", "Three", "Four", "Five"), 0);
        _nowPlaying.SetRepeat(RepeatMode.All);
        _nowPlaying.SetKeepPlayed(1);

        foreach (var title in new[] { "Two", "Three", "Four", "Five", "One", "Two", "Three" })
        {
            _nowPlaying.Next();
            Assert.Equal(5, _recorder.WaitFor(s => Plays(s, title)).Entries.Count);
            _recorder.Clear();
        }

        _nowPlaying.SetRepeat(RepeatMode.Off);
        Assert.Equal(5, _recorder.WaitFor(s => s.Repeat == RepeatMode.Off).Entries.Count); // not at once: another click may turn it on again
        _nowPlaying.Next();
        Assert.Equal(["Three", "Four", "Five"], TitlesOf(_recorder.WaitFor(s => Plays(s, "Four")).Entries));
    }

    [Fact]
    public async Task The_track_the_user_selected_plays_next_once()
    {
        var tracks = await AddTracksAsync("One", "Two", "Three", "Four");
        await _nowPlaying.PlayNowAsync(tracks, 0);

        _nowPlaying.FollowCursor(tracks[2]);

        _recorder.WaitFor(s => s.Next?.Track == tracks[2]);
        _nowPlaying.Next();
        Assert.Equal(tracks[3], _recorder.WaitFor(s => Plays(s, "Three")).Next!.Track);
        _recorder.Clear();
        _nowPlaying.PlayEntry(IdOf(0));
        Assert.Equal(tracks[1], _recorder.WaitFor(s => Plays(s, "One")).Next!.Track); // the selection is used up
    }

    [Fact]
    public async Task The_selected_track_also_plays_when_the_playing_one_ends_and_joins_the_list_when_it_is_not_in_it()
    {
        var tracks = await AddTracksAsync("One", "Two", "Three");
        await _nowPlaying.PlayNowAsync([tracks[0], tracks[1]], 0);

        _nowPlaying.FollowCursor(tracks[2]);
        _recorder.WaitFor(s => s.Next?.Track == tracks[2]);
        Assert.Equal(["One", "Two"], ListTitles);

        PlayOut(_nowPlaying, () => _nowPlaying.Current is { State: PlayerState.Stopped }, "the list has ended");
        Assert.Equal(["One", "Three"], Started());
        Assert.Equal(["One", "Two", "Three"], ListTitles);
    }

    [Fact]
    public async Task Queued_entries_and_repeat_one_come_before_the_selected_track_which_then_plays()
    {
        var tracks = await AddTracksAsync("One", "Two", "Three", "Four");
        await _nowPlaying.PlayNowAsync(tracks, 0);
        await _nowPlaying.QueueNextAsync([tracks[1]]);
        _nowPlaying.FollowCursor(tracks[3]);
        _recorder.Clear();

        _nowPlaying.Next();
        WaitUntilPlays("Two");
        _nowPlaying.SetRepeat(RepeatMode.One);
        Assert.Equal(tracks[1], _recorder.WaitFor(s => s.Repeat == RepeatMode.One).Next!.Track);
        _nowPlaying.Next();
        WaitUntilPlays("Four");
    }

    [Fact]
    public async Task A_selection_that_is_withdrawn_playing_already_or_followed_by_a_new_list_does_not_play_next()
    {
        var tracks = await AddTracksAsync("One", "Two", "Three");
        await _nowPlaying.PlayNowAsync(tracks, 0);

        _nowPlaying.FollowCursor(tracks[2]);
        _nowPlaying.FollowCursor(null);
        _nowPlaying.Next();
        WaitUntilPlays("Two");

        _nowPlaying.FollowCursor(tracks[1]);
        _nowPlaying.Next();
        WaitUntilPlays("Three");

        _nowPlaying.FollowCursor(tracks[1]);
        await _nowPlaying.PlayNowAsync([tracks[0], tracks[2], tracks[1]], 0);
        Assert.Equal(tracks[2], _nowPlaying.Current.Next!.Track);
    }

    [Fact]
    public async Task A_selected_track_that_cannot_play_is_passed_over_for_the_normal_order()
    {
        var tracks = await AddTracksAsync("One", "Two", "Three");
        File.Delete(Path.Combine(_music, "Three.mp3"));
        await _nowPlaying.PlayNowAsync(tracks, 0);

        _nowPlaying.FollowCursor(tracks[2]);
        _nowPlaying.Next();

        var two = _recorder.WaitFor(s => Plays(s, "Two"));
        Assert.EndsWith("Three.mp3", two.PassedOver!.Path, StringComparison.Ordinal);
        Assert.Equal(3, two.Entries.Count);
    }

    /// <summary>Takes Tracks out of the Library, as nothing in Kitara does yet; their files stay.</summary>
    private void DeleteFromLibrary(IReadOnlyCollection<TrackId> tracks)
    {
        using var database = new SqliteConnection($"Data Source={Path.Combine(_library.Folder, SqliteLibrary.DatabaseFileName)}");
        database.Open();
        using var delete = database.CreateCommand();
        delete.CommandText = $"DELETE FROM track WHERE id IN ({string.Join(",", tracks.Select(track => track.Value))})";
        Assert.Equal(tracks.Count, delete.ExecuteNonQuery());
    }

    [Fact]
    public async Task A_track_that_left_the_library_plays_by_its_path_with_its_files_tags()
    {
        var tracks = await AddTracksAsync("One", "Two");
        await _nowPlaying.PlayNowAsync(tracks, 0);
        DeleteFromLibrary([tracks[1]]);

        _nowPlaying.Next();

        _recorder.WaitFor(s => Plays(s, "Two"));
    }
}
