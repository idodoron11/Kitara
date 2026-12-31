namespace Kitara.Playback.Tests;

// With a longer buffer the next Entry is prepared that much sooner.
public sealed partial class NowPlayingJoinTests
{
    private static readonly TimeSpan LongBuffer = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task With_a_long_buffer_the_next_entry_is_prepared_as_much_sooner()
    {
        _nowPlaying.SetBufferLength(LongBuffer);
        await _nowPlaying.PlayNowAsync(await AddToneAsync("AB", 36), 0);
        HearUntil(2.4);
        _recorder.WaitFor(snapshot => snapshot.Position == TimeSpan.FromSeconds(2.4));
        await _nowPlaying.QueueLastAsync([]); // all that this led to has run
        Assert.Empty(_watched.Asked);

        HearUntil(2.6);
        WaitUntil(() => _watched.CanJoin == "B", "B is prepared");
        HearUntil(37);

        AssertHeardTone(37);
    }

    [Fact]
    public async Task A_longer_buffer_that_is_chosen_while_an_entry_plays_counts_for_what_follows_that()
    {
        await _nowPlaying.PlayNowAsync(await AddToneAsync("AB", 20), 0);
        HearUntil(1);
        _nowPlaying.Settle(_player);
        Assert.Empty(_watched.Asked);

        _nowPlaying.SetBufferLength(LongBuffer);

        WaitUntil(() => _watched.CanJoin == "B", "B is prepared");
        HearUntil(21);
        AssertHeardTone(21);
    }

    [Fact]
    public async Task What_is_queued_at_the_last_moment_follows_also_when_all_of_another_was_read_ahead()
    {
        await AddToneAsync(Pool, 8);
        _nowPlaying.SetBufferLength(LongBuffer);
        await _nowPlaying.PlayNowAsync([_tracks["A"], _tracks["B"]], 0);
        WaitUntil(() => _watched.CanJoin == "B", "B is ready");
        HearUntil(7.9);

        QueueNext("E");
        _nowPlaying.Settle(_player);
        WaitUntil(() => _watched.CanJoin == "E", "E is ready");
        HearUntil(9);

        AssertHeard([First, new Played("E", null)], 8);
    }
}
