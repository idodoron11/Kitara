using Kitara.Library;

namespace Kitara.Playback.Tests;

// Playing a selection or an album now, and queueing Tracks that are already in the list.
public sealed partial class QueueingTests
{
    [Fact]
    public async Task Playing_tracks_now_starts_the_first_the_library_still_has()
    {
        await AddAsync(["A", "B", "C"]);
        await PlayAsync("A");

        await _nowPlaying.PlayNowAsync([new TrackId(long.MaxValue), .. Tracks("C", "B")]);
        Assert.Equal(["C", "B"], List);
        Assert.Equal("C", Playing);

        await _nowPlaying.PlayNowAsync([]);
        Assert.Equal(["C", "B"], List);
    }

    [Fact]
    public async Task Playing_an_album_now_replaces_the_list_with_all_of_it()
    {
        await AddAsync(["A1", "A2", "A3", "B1"]);
        await PlayAsync("B1");

        await _nowPlaying.PlayAlbumNowAsync(_tracks["A2"], startAtTrack: false);
        Assert.Equal(["A1", "A2", "A3"], List);
        Assert.Equal("A1", Playing);

        await _nowPlaying.PlayAlbumNowAsync(_tracks["A2"], startAtTrack: true);
        Assert.Equal(["A1", "A2", "A3"], List);
        Assert.Equal("A2", Playing);
    }

    [Fact]
    public async Task A_track_without_an_album_plays_alone_only_when_it_is_what_to_start_at()
    {
        await AddAsync(["A", "B"], _ => null);
        await PlayAsync("B");

        await _nowPlaying.PlayAlbumNowAsync(_tracks["A"], startAtTrack: false);
        Assert.Equal(["B"], List);

        await _nowPlaying.PlayAlbumNowAsync(_tracks["A"], startAtTrack: true);
        Assert.Equal(["A"], List);
        Assert.Equal("A", Playing);
    }

    [Fact]
    public async Task Queue_next_and_play_starts_the_first_and_what_was_queued_plays_after_the_others()
    {
        await AddAsync(["A", "B", "X", "Y", "Z"]);
        await PlayAsync("A", "B");
        await _nowPlaying.QueueNextAsync(Tracks("Z"));

        await _nowPlaying.QueueNextAndPlayAsync(Tracks("X", "Y"));

        Assert.Equal(["A", "X", "Y", "Z", "B"], List);
        Assert.Equal("X", Playing);
        Assert.Equal(["Y", "Z"], Queued);
        foreach (var title in new[] { "Y", "Z", "B" }) NextStarts(title);
    }

    [Fact]
    public async Task Queue_next_and_play_starts_an_empty_list()
    {
        await AddAsync(["A", "B"]);

        await _nowPlaying.QueueNextAndPlayAsync(Tracks("A", "B"));

        Assert.Equal(["A", "B"], List);
        Assert.Equal("A", Playing);
        Assert.Equal(PlayerState.Playing, _nowPlaying.Current.State);
    }

    [Fact]
    public async Task Tracks_already_in_the_list_are_reported_instead_of_added_when_asked()
    {
        await AddAsync(["A1", "A2", "B1", "B2"]);
        await PlayAsync("A1", "A2");

        Assert.Equal(Tracks("A2", "A1"), await _nowPlaying.QueueNextAsync(Tracks("A2", "B1", "A1"), DuplicateTracks.Report));
        Assert.Equal(Tracks("A2"), await _nowPlaying.QueueLastAsync(Tracks("A2"), DuplicateTracks.Report));
        Assert.Equal(Tracks("A1", "A2"), await _nowPlaying.QueueAlbumNextAsync(_tracks["A2"], DuplicateTracks.Report));
        Assert.Equal(Tracks("A2"), await _nowPlaying.QueueNextAndPlayAsync(Tracks("A2"), DuplicateTracks.Report));
        Assert.Equal(["A1", "A2"], List);
        Assert.Equal("A1", Playing);

        Assert.Empty(await _nowPlaying.QueueLastAsync(Tracks("B1", "B2"), DuplicateTracks.Report));
        Assert.Equal(["A1", "A2", "B1", "B2"], List);
    }

    [Fact]
    public async Task Tracks_already_in_the_list_can_be_left_out_or_added_again()
    {
        await AddAsync(["A1", "A2", "B1", "B2"]);
        await PlayAsync("A1", "B1");

        Assert.Empty(await _nowPlaying.QueueLastAsync(Tracks("A1", "A2"), DuplicateTracks.LeaveOut));
        Assert.Equal(["A1", "B1", "A2"], List);
        await _nowPlaying.QueueAlbumNextAsync(_tracks["B1"], DuplicateTracks.LeaveOut);
        Assert.Equal(["A1", "B2", "B1", "A2"], List);
        await _nowPlaying.QueueNextAndPlayAsync(Tracks("A1"), DuplicateTracks.LeaveOut);
        Assert.Equal("A1", Playing);
        Assert.Equal(["A1", "B2", "B1", "A2"], List);

        await _nowPlaying.QueueLastAsync(Tracks("A1"), DuplicateTracks.Add);
        Assert.Equal(["A1", "B2", "B1", "A2", "A1"], List);
    }

    [Fact]
    public async Task A_file_that_was_played_from_outside_the_library_is_a_duplicate_of_its_track()
    {
        var path = Kitara.Tags.Tests.TaggedMedia.Mp3(_music, "A.mp3", new Kitara.Tags.Tests.TestTags(Title: "A"));
        await _nowPlaying.PlayFileAsync(path);
        await _library.ScanAsync([_music], TestContext.Current.CancellationToken);
        var track = (await _library.ReadTrackListAsync(new TrackListQuery([Kitara.Fields.FieldCode.Title]), TestContext.Current.CancellationToken)).TrackAt(0);

        Assert.Equal([track], await _nowPlaying.QueueNextAsync([track], DuplicateTracks.Report));
    }

    [Fact]
    public async Task With_repeat_one_what_is_played_now_becomes_the_repeated_track()
    {
        await AddAsync(["A1", "A2", "B1", "B2"]);
        await PlayAsync("A1", "A2");
        _nowPlaying.SetRepeat(RepeatMode.One);

        foreach (var (play, title) in new (Func<Task>, string)[]
        {
            (() => _nowPlaying.PlayNowAsync(Tracks("A1", "B1", "B2"), 1), "B1"),
            (() => _nowPlaying.PlayNowAsync(Tracks("A2", "B1")), "A2"),
            (() => _nowPlaying.PlayAlbumNowAsync(_tracks["B2"], startAtTrack: true), "B2"),
            (() => _nowPlaying.QueueNextAndPlayAsync(Tracks("A1", "A2")), "A1"),
        })
        {
            await play();
            Assert.Equal(title, Playing);
            Assert.Equal(RepeatMode.One, _nowPlaying.Current.Repeat);
            Assert.Equal(_nowPlaying.Current.Playing!.Entry, _nowPlaying.Current.Next);
        }
    }

    [Fact]
    public async Task Playing_now_clears_stop_after_current()
    {
        await AddAsync(["A", "B"]);
        foreach (var play in new Func<Task>[] { () => _nowPlaying.PlayNowAsync(Tracks("B")), () => _nowPlaying.QueueNextAndPlayAsync(Tracks("B")) })
        {
            await PlayAsync("A");
            _nowPlaying.ToggleStopAfterCurrent();
            _recorder.WaitFor(s => s.StopAfter is not null);

            await play();

            Assert.Null(_nowPlaying.Current.StopAfter);
            Assert.Equal("B", Playing);
            _recorder.Clear();
        }
    }
}
