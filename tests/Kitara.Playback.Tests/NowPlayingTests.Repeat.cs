using Kitara.Audio;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Playback.Tests;

// Repeat: what starts by itself when a Track ends, and what Next and Previous do meanwhile.
public sealed partial class NowPlayingTests
{
    [Fact]
    public async Task Repeat_is_off_until_set_and_changes_what_plays_next()
    {
        var tracks = await AddTracksAsync("One", "Two");
        await _nowPlaying.PlayNowAsync(tracks, 1);
        Assert.Equal(RepeatMode.Off, _nowPlaying.Current.Repeat);
        Assert.Null(_nowPlaying.Current.Next);

        _nowPlaying.SetRepeat(RepeatMode.All);
        Assert.Equal("One.mp3", Path.GetFileName(_recorder.WaitFor(s => s.Repeat == RepeatMode.All).Next!.Path));

        _nowPlaying.SetRepeat(RepeatMode.One);
        Assert.Equal("Two.mp3", Path.GetFileName(_recorder.WaitFor(s => s.Repeat == RepeatMode.One).Next!.Path));
    }

    [Fact]
    public async Task Repeat_one_plays_the_track_again_at_its_end_every_time_and_next_still_moves_on()
    {
        await _nowPlaying.PlayNowAsync(await AddTracksAsync("One", "Two"), 0);
        _nowPlaying.SetRepeat(RepeatMode.One);

        PlayOut(_nowPlaying, () => Started().Length == 4, "One has played three times");
        Assert.Equal(["One", "One", "One", "One"], Started());

        _nowPlaying.Next();
        _recorder.WaitFor(s => Plays(s, "Two"));
        _nowPlaying.Previous();
        _nowPlaying.Pause();
        Assert.Equal("One", Title(_recorder.WaitFor(s => s.State == PlayerState.Paused)));
    }

    [Fact]
    public async Task Repeat_all_goes_from_the_last_entry_to_the_first_at_its_end_and_on_next()
    {
        await _nowPlaying.PlayNowAsync(await AddTracksAsync("One", "Two"), 1);
        _nowPlaying.SetRepeat(RepeatMode.All);

        PlayOut(_nowPlaying, () => Started().Length == 3, "the list has started again");
        Assert.Equal(["Two", "One", "Two"], Started());

        _nowPlaying.Next();
        _nowPlaying.Pause();
        Assert.Equal("One", Title(_recorder.WaitFor(s => s.State == PlayerState.Paused)));
    }

    [Fact]
    public async Task Repeat_all_with_nothing_playable_stops_after_one_pass()
    {
        var tracks = await AddTracksAsync("One", "Two", "Three");
        Lose("One");
        Lose("Three");
        await _nowPlaying.PlayNowAsync(tracks, 1);
        _nowPlaying.SetRepeat(RepeatMode.All);
        Spoil("Two");

        _nowPlaying.Next();

        var stopped = _recorder.WaitFor(s => s.State == PlayerState.Stopped);
        Assert.Equal("Two", Title(stopped));
        Assert.Equal("Two.mp3", Path.GetFileName(stopped.PassedOver!.Path));
        Assert.False(stopped.HasPlayableEntry);
    }

    [Fact]
    public async Task Repeat_all_stops_once_every_file_has_broken_while_it_played()
    {
        var tracks = await AddTracksAsync("One", "Two");
        using var engine = new BreakingEngine(_engine);
        using var player = new Player(engine, NullLogger<Player>.Instance);
        using var nowPlaying = new NowPlaying(player, _library, NullLogger<NowPlaying>.Instance);
        using var recorder = new NowPlayingRecorder(nowPlaying);
        nowPlaying.SetRepeat(RepeatMode.All);
        await nowPlaying.PlayNowAsync(tracks, 0);

        engine.Break(AudioError.CorruptFile);
        recorder.WaitFor(s => Plays(s, "Two"));
        engine.Break(AudioError.CorruptFile);

        Assert.Equal("Two", Title(recorder.WaitFor(s => s.State == PlayerState.Stopped)));
    }

    [Theory]
    [InlineData(RepeatMode.One, 0.9, "One")]
    [InlineData(RepeatMode.One, 1.5, "Two")]
    [InlineData(RepeatMode.All, 1.5, "One")]
    public async Task With_repeat_one_previous_starts_the_track_again_after_one_second(RepeatMode repeat, double seconds, string expected)
    {
        await _nowPlaying.PlayNowAsync(await AddTracksAsync("One", "Two"), 1);
        _nowPlaying.SetRepeat(repeat);
        _nowPlaying.Seek(TimeSpan.FromSeconds(seconds));
        _recorder.WaitFor(s => s.Position == TimeSpan.FromSeconds(seconds));
        _recorder.Clear();

        Assert.Equal([expected], StartedBy(_nowPlaying.Previous));
        Assert.Equal(TimeSpan.Zero, _nowPlaying.Current.Position);
    }

    [Fact]
    public async Task Previous_at_the_first_entry_does_not_wrap_with_repeat_all()
    {
        await _nowPlaying.PlayNowAsync(await AddTracksAsync("One", "Two"), 0);
        _nowPlaying.SetRepeat(RepeatMode.All);
        _recorder.WaitFor(s => s.Repeat == RepeatMode.All);
        _recorder.Clear();

        Assert.Empty(StartedBy(_nowPlaying.Previous).Skip(1)); // at most still the first
        Assert.Equal("One", Title(_nowPlaying.Current));
    }

    [Theory]
    [InlineData(RepeatMode.One, false)]
    [InlineData(RepeatMode.All, true)]
    public async Task Previous_album_does_nothing_with_repeat_one(RepeatMode repeat, bool moves)
    {
        var tracks = await AddAlbumsAsync("A1", "B1");
        _nowPlaying.SetRepeat(repeat);
        await PlayListAsync(tracks, ["A1", "B1"], 1);

        Assert.Equal(moves ? ["A1"] : [], StartedBy(_nowPlaying.PreviousAlbum));
        Assert.Equal(PlayerState.Playing, _nowPlaying.Current.State);
    }

    [Theory]
    [InlineData(RepeatMode.All, "A1")]
    [InlineData(RepeatMode.One, null)]
    public async Task Next_album_goes_from_the_last_album_to_the_first_only_with_repeat_all(RepeatMode repeat, string? expected)
    {
        var tracks = await AddAlbumsAsync("A1", "B1", "B2");
        _nowPlaying.SetRepeat(repeat);
        await PlayListAsync(tracks, ["A1", "B1", "B2"], 1);

        Assert.Equal(expected is null ? [] : [expected], StartedBy(_nowPlaying.NextAlbum));
    }

    [Fact]
    public async Task Repeat_one_keeps_the_queued_entries_waiting_until_the_user_moves_on()
    {
        var tracks = await AddTracksAsync("One", "Two", "Three");
        await _nowPlaying.PlayNowAsync([tracks[0], tracks[1]], 0);
        await _nowPlaying.QueueNextAsync([tracks[2]]);
        _nowPlaying.SetRepeat(RepeatMode.One);

        PlayOut(_nowPlaying, () => Started().Length == 2, "One has started again");
        Assert.Equal(["One", "One"], Started());
        Assert.Single(_nowPlaying.Current.Queued);

        _nowPlaying.Next();
        _recorder.WaitFor(s => Plays(s, "Three"));
    }

    [Fact]
    public async Task Starting_the_list_again_does_not_queue_its_once_queued_entries_again()
    {
        var tracks = await AddTracksAsync("One", "Two", "Three");
        await _nowPlaying.PlayNowAsync([tracks[0], tracks[1]], 0);
        await _nowPlaying.QueueNextAsync([tracks[2]]);
        _nowPlaying.SetRepeat(RepeatMode.All);

        foreach (var title in new[] { "Three", "Two", "One" })
        {
            _recorder.Clear();
            _nowPlaying.Next();
            _recorder.WaitFor(s => Plays(s, title));
        }

        Assert.Empty(_nowPlaying.Current.Queued);
        Assert.Equal("Three.mp3", Path.GetFileName(_nowPlaying.Current.Next!.Path)); // in list order now
    }
}
