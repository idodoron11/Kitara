namespace Kitara.Playback.Tests;

// Stop after current, and after a chosen later Entry.
public sealed partial class NowPlayingTests
{
    private EntryId IdOf(int index) => _nowPlaying.Current.Entries[index].Id;

    private NowPlayingSnapshot PlayOutUntilStopped()
    {
        PlayOut(_nowPlaying, () => _nowPlaying.Current.State == PlayerState.Stopped, "playback has stopped");
        return _nowPlaying.Current;
    }

    [Theory]
    [InlineData(RepeatMode.Off)]
    [InlineData(RepeatMode.One)]
    public async Task Stop_after_current_stops_at_the_tracks_end_and_play_then_starts_the_following_entry(RepeatMode repeat)
    {
        await _nowPlaying.PlayNowAsync(await AddTracksAsync("One", "Two", "Three"), 0);
        _nowPlaying.SetRepeat(repeat);

        _nowPlaying.ToggleStopAfterCurrent();

        var set = _recorder.WaitFor(s => s.StopAfter is not null);
        Assert.Equal(IdOf(0), set.StopAfter);
        Assert.Null(set.Next);
        var stopped = PlayOutUntilStopped();
        Assert.Equal("One", Title(stopped)); // the ended Track stays the current one
        Assert.True(stopped.HasPlayableEntry);
        Assert.Null(stopped.StopAfter);
        Assert.Equal(["One"], Started());

        _nowPlaying.TogglePlayPause();
        _recorder.WaitFor(s => Plays(s, "Two"));
        _nowPlaying.Stop();
        _recorder.WaitFor(s => s.State == PlayerState.Stopped && Title(s) == "Two");
        _recorder.Clear();
        _nowPlaying.Play(); // an ordinary stop: the same Track again
        _recorder.WaitFor(s => Plays(s, "Two"));
    }

    [Theory]
    [InlineData(RepeatMode.Off, "Two")]
    [InlineData(RepeatMode.All, "One")]
    public async Task After_a_stop_at_the_last_entry_play_starts_the_first_with_repeat_all_and_else_the_last_again(RepeatMode repeat, string expected)
    {
        await _nowPlaying.PlayNowAsync(await AddTracksAsync("One", "Two"), 1);
        _nowPlaying.SetRepeat(repeat);
        _nowPlaying.ToggleStopAfterCurrent();
        PlayOutUntilStopped();
        _recorder.Clear();

        _nowPlaying.Play();

        _recorder.WaitFor(s => Plays(s, expected));
    }

    [Fact]
    public async Task Toggling_stop_after_current_again_clears_it()
    {
        await _nowPlaying.PlayNowAsync(await AddTracksAsync("One", "Two"), 0);

        _nowPlaying.ToggleStopAfterCurrent();
        _recorder.WaitFor(s => s.StopAfter is not null);
        _recorder.Clear();
        _nowPlaying.ToggleStopAfterCurrent();

        Assert.NotNull(_recorder.WaitFor(s => s.StopAfter is null).Next);
        PlayOutUntilStopped();
        Assert.Equal(["One", "Two"], Started());
    }

    [Fact]
    public async Task Without_a_playing_entry_stop_after_current_does_nothing()
    {
        _nowPlaying.ToggleStopAfterCurrent();
        await _nowPlaying.PlayNowAsync(await AddTracksAsync("One", "Two"), 0);

        Assert.Null(_nowPlaying.Current.StopAfter);
    }

    [Theory]
    [InlineData(RepeatMode.Off)]
    [InlineData(RepeatMode.All)]
    public async Task Playback_stops_after_a_chosen_later_entry(RepeatMode repeat)
    {
        await _nowPlaying.PlayNowAsync(await AddTracksAsync("One", "Two", "Three"), 0);
        _nowPlaying.SetRepeat(repeat);

        _nowPlaying.SetStopAfter(IdOf(1));

        Assert.NotNull(_recorder.WaitFor(s => s.StopAfter == IdOf(1)).Next);
        Assert.Equal("Two", Title(PlayOutUntilStopped()));
        Assert.Null(_nowPlaying.Current.StopAfter);
        Assert.Equal(["One", "Two"], Started());
        _nowPlaying.Play();
        _recorder.WaitFor(s => Plays(s, "Three"));
    }

    [Fact]
    public async Task The_same_track_twice_stops_after_the_chosen_entry_only()
    {
        var tracks = await AddTracksAsync("One");
        await _nowPlaying.PlayNowAsync([tracks[0], tracks[0], tracks[0]], 0);

        _nowPlaying.SetStopAfter(IdOf(1));

        Assert.Equal(IdOf(1), PlayOutUntilStopped().Playing!.Entry.Id);
    }

    [Fact]
    public async Task A_chosen_entry_can_be_changed_or_cleared_and_one_not_in_the_list_is_ignored()
    {
        await _nowPlaying.PlayNowAsync(await AddTracksAsync("One", "Two", "Three"), 0);

        _nowPlaying.SetStopAfter(IdOf(1));
        _nowPlaying.SetStopAfter(new EntryId(long.MaxValue));
        _nowPlaying.SetStopAfter(IdOf(2));
        _recorder.WaitFor(s => s.StopAfter == IdOf(2));
        Assert.All(_recorder.Seen, seen => Assert.NotEqual(new EntryId(long.MaxValue), seen.Snapshot.StopAfter));
        _recorder.Clear();
        _nowPlaying.SetStopAfter(null);
        _recorder.WaitFor(s => s.StopAfter is null);
    }

    [Fact]
    public async Task When_the_chosen_entry_cannot_play_playback_stops_before_it_instead_of_going_past()
    {
        var tracks = await AddTracksAsync("One", "Two", "Three");
        Lose("Two");
        await _nowPlaying.PlayNowAsync(tracks, 0);
        _nowPlaying.SetStopAfter(IdOf(1));

        var stopped = PlayOutUntilStopped();

        Assert.Equal("One", Title(stopped));
        Assert.Null(stopped.StopAfter);
        Assert.Equal("Two.mp3", Path.GetFileName(stopped.PassedOver!.Path));
        _nowPlaying.Play();
        _recorder.WaitFor(s => Plays(s, "Three"));
        Assert.Equal(["One", "Three"], Started());
    }

    public static TheoryData<string> ManualMoves => ["Next", "Previous", "NextAlbum", "PreviousAlbum", "Stop", "PlayNow"];

    [Theory]
    [MemberData(nameof(ManualMoves))]
    public async Task Any_stop_skip_or_play_now_clears_it(string move)
    {
        var tracks = await AddAlbumsAsync("A1", "B1", "C1", "D1");
        await PlayListAsync(tracks, ["A1", "B1", "C1", "D1"], 1);
        foreach (var target in new[] { 1, 3 })
        {
            _nowPlaying.SetStopAfter(IdOf(target));
            _recorder.WaitFor(s => s.StopAfter is not null);
            _recorder.Clear();

            switch (move)
            {
                case "Next": _nowPlaying.Next(); break;
                case "Previous": _nowPlaying.Previous(); break;
                case "NextAlbum": _nowPlaying.NextAlbum(); break;
                case "PreviousAlbum": _nowPlaying.PreviousAlbum(); break;
                case "Stop": _nowPlaying.Stop(); break;
                default: await PlayListAsync(tracks, ["A1", "B1", "C1", "D1"], 1); break;
            }

            if (move == "PlayNow") Assert.Null(_nowPlaying.Current.StopAfter);
            else _recorder.WaitFor(s => s.StopAfter is null);
            await PlayListAsync(tracks, ["A1", "B1", "C1", "D1"], 1);
        }
    }

    [Fact]
    public async Task Next_clears_it_even_when_there_is_nothing_to_move_to()
    {
        await _nowPlaying.PlayNowAsync(await AddTracksAsync("One"), 0);
        _nowPlaying.ToggleStopAfterCurrent();
        _recorder.WaitFor(s => s.StopAfter is not null);
        _recorder.Clear();

        _nowPlaying.Next();

        Assert.True(Plays(_recorder.WaitFor(s => s.StopAfter is null), "One"));
    }

    [Fact]
    public async Task Pausing_and_seeking_keep_it()
    {
        await _nowPlaying.PlayNowAsync(await AddTracksAsync("One", "Two"), 0);
        _nowPlaying.ToggleStopAfterCurrent();
        _nowPlaying.Pause();
        _nowPlaying.Seek(TimeSpan.FromSeconds(2));
        _nowPlaying.Play();

        Assert.Equal("One", Title(PlayOutUntilStopped()));
        Assert.Equal(["One"], Started());
    }

    [Fact]
    public async Task Set_while_stopped_it_stops_after_the_entry_that_play_starts()
    {
        await _nowPlaying.PlayNowAsync(await AddTracksAsync("One", "Two", "Three"), 0);
        _nowPlaying.ToggleStopAfterCurrent();
        PlayOutUntilStopped();

        _nowPlaying.ToggleStopAfterCurrent(); // Play goes on with Two
        _nowPlaying.Play();
        _recorder.WaitFor(s => Plays(s, "Two"));
        Assert.Equal("Two", Title(PlayOutUntilStopped()));

        Assert.Equal(["One", "Two"], Started());
    }

    [Fact]
    public async Task After_a_stop_play_goes_on_with_the_queued_entries()
    {
        var tracks = await AddTracksAsync("One", "Two", "Three");
        await _nowPlaying.PlayNowAsync([tracks[0], tracks[1]], 0);
        await _nowPlaying.QueueNextAsync([tracks[2]]);
        _nowPlaying.ToggleStopAfterCurrent();
        PlayOutUntilStopped();
        Assert.Single(_nowPlaying.Current.Queued);

        _nowPlaying.Play();
        _recorder.WaitFor(s => Plays(s, "Three"));
    }
}
