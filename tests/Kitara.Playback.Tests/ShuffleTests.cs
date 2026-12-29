using Kitara.Fields;
using Kitara.Library;
using Kitara.Tags.Tests;

namespace Kitara.Playback.Tests;

/// <summary>
/// Shuffle through the public interface, from seeded random numbers, with the real player and Audio
/// engine over capture output and a real <b>Library</b> in a temporary folder.
/// </summary>
public sealed partial class ShuffleTests : NowPlayingTestBase
{
    private static readonly string[] Ten = ["A1", "B1", "C1", "D1", "E1", "F1", "G1", "H1", "I1", "J1"];
    private static readonly string[] Albums = ["A1", "A2", "A3", "B1", "B2", "B3", "C1", "C2", "C3", "D1", "D2", "D3"];

    private NowPlaying _nowPlaying;

    public ShuffleTests() => _nowPlaying = Start(1);

    public override void Dispose()
    {
        _nowPlaying.Dispose();
        base.Dispose();
    }

    /// <summary>Starts Now Playing over with other random numbers; the list comes back.</summary>
    private void StartOver(int seed)
    {
        _nowPlaying.Dispose();
        _nowPlaying = Start(seed);
    }

    /// <summary>Adds a Track per title: its album is the title's first letter, its track number the last digit and its disc the digit between, if any.</summary>
    private async Task AddAsync(params string[] titles)
    {
        foreach (var title in titles)
        {
            TaggedMedia.Mp3(_music, title + ".mp3", new TestTags(
                Title: title, Artist: "Artist", Album: title[..1],
                DiscNo: title.Length > 2 ? (uint)(title[1] - '0') : 0, TrackNo: (uint)(title[^1] - '0')));
        }

        await ScanAsync();
    }

    private TrackId[] Tracks(params string[] titles) => [.. titles.Select(title => _tracks[title])];

    private string? TitleOf(Entry? entry) => entry is null ? null : _titles[entry.Track!.Value];

    private string[] List => [.. _nowPlaying.Current.Entries.Select(entry => TitleOf(entry)!)];

    private string? Playing => TitleOf(_nowPlaying.Current.Playing?.Entry);

    /// <summary>Waits until everything asked before has run.</summary>
    private Task SettleAsync() => _nowPlaying.QueueLastAsync([]);

    private async Task ShuffleAsync(bool on = true)
    {
        _nowPlaying.SetShuffle(on);
        await SettleAsync();
        Assert.Equal(on, _nowPlaying.Current.IsShuffled);
    }

    private async Task<string> NextAsync()
    {
        _nowPlaying.Next();
        await SettleAsync();
        return Playing!;
    }

    private async Task<string> PreviousAsync()
    {
        _nowPlaying.Previous();
        await SettleAsync();
        return Playing!;
    }

    /// <summary>Moves on while something follows and gives what started, at most <paramref name="most"/>; each time what the snapshot said would.</summary>
    private async Task<List<string>> PlayOnAsync(int most = 100)
    {
        var played = new List<string>();
        while (played.Count < most && TitleOf(_nowPlaying.Current.Next) is { } next)
        {
            Assert.Equal(next, await NextAsync());
            played.Add(next);
        }

        return played;
    }

    [Fact]
    public async Task Play_shuffled_leaves_out_tracks_the_library_does_not_have_and_still_begins_with_the_chosen_one()
    {
        await AddAsync("A1", "B1", "C1", "D1");
        var unknown = new TrackId(long.MaxValue);

        await _nowPlaying.PlayShuffledAsync([unknown, _tracks["A1"], unknown, .. Tracks("B1", "C1", "D1")], first: 4);

        Assert.Equal("C1", Playing);
        Assert.Equal(["A1", "B1", "C1", "D1"], List.Order());
    }

    [Fact]
    public async Task An_entry_chosen_in_the_list_starts_the_history_over_and_the_rest_of_the_order_stays()
    {
        await AddAsync(Ten);
        await _nowPlaying.PlayNowAsync(Tracks(Ten), 0);
        await ShuffleAsync();
        await NextAsync();
        await NextAsync();
        string[] upcoming = [.. _nowPlaying.Current.Upcoming.Select(entry => TitleOf(entry)!)];
        var chosen = _nowPlaying.Current.Upcoming[3];

        _nowPlaying.PlayEntry(chosen.Id);
        await SettleAsync();

        Assert.Equal(upcoming[3], Playing);
        string[] rest = [.. upcoming.Where(title => title != upcoming[3])];
        Assert.Equal(rest, _nowPlaying.Current.Upcoming.Select(TitleOf));
        Assert.Equal(upcoming[3], await PreviousAsync()); // nothing played before it
        Assert.Equal(rest, await PlayOnAsync());

        _nowPlaying.PlayEntry(_nowPlaying.Current.Entries[0].Id); // one that played, with nothing left to play
        await SettleAsync();
        Assert.Equal("A1", Playing);
        Assert.Null(_nowPlaying.Current.Next);
    }

    [Fact]
    public async Task Keeping_the_last_played_removes_what_played_longest_ago_wherever_it_is_in_the_list()
    {
        await AddAsync(Ten);
        await _nowPlaying.PlayNowAsync(Tracks(Ten), 4);
        await ShuffleAsync();
        _nowPlaying.SetKeepPlayed(2);
        List<string> played = ["E1", .. await PlayOnAsync(5)];

        Assert.Equal(Ten.Except(played[..3]), List);
        Assert.Equal(played[4], await PreviousAsync());
        Assert.Equal(played[3], await PreviousAsync());
        Assert.Equal(played[3], await PreviousAsync()); // no earlier one is left

        await PlayOnAsync();
        Assert.Equal(3, List.Length);
    }

    [Fact]
    public async Task Keeping_the_last_played_removes_nothing_while_repeat_all_is_on_and_never_what_plays_again()
    {
        await AddAsync(Ten);
        await _nowPlaying.PlayNowAsync(Tracks(Ten), 0);
        await ShuffleAsync();
        _nowPlaying.SetRepeat(RepeatMode.All);
        _nowPlaying.SetKeepPlayed(3);
        Assert.Equal(14, (await PlayOnAsync(14)).Count); // into the second round
        Assert.Equal(Ten, List);

        _nowPlaying.SetRepeat(RepeatMode.Off);
        var last = await PlayOnAsync();

        Assert.Equal(5, last.Count); // the rest of the round, with none of it removed
        Assert.Equal(4, List.Length);
    }

    [Fact]
    public async Task The_track_the_user_selected_plays_next_and_the_rest_of_the_order_stays()
    {
        await AddAsync(Ten);
        await _nowPlaying.PlayNowAsync(Tracks(Ten), 0);
        await ShuffleAsync();
        string[] upcoming = [.. _nowPlaying.Current.Upcoming.Select(entry => TitleOf(entry)!)];

        _nowPlaying.FollowCursor(_tracks[upcoming[4]]);
        await SettleAsync();

        Assert.Equal(upcoming[4], await NextAsync());
        Assert.Equal(upcoming.Where(title => title != upcoming[4]), _nowPlaying.Current.Upcoming.Select(TitleOf));
        Assert.Equal("A1", await PreviousAsync());
    }

    [Fact]
    public async Task Turning_shuffle_on_keeps_the_playing_entry_and_plays_every_other_once_in_random_order()
    {
        await AddAsync(Ten);
        await _nowPlaying.PlayNowAsync(Tracks(Ten), 4);
        Assert.False(_nowPlaying.Current.IsShuffled);

        var orders = new List<string>();
        foreach (var seed in new[] { 1, 2, 1 })
        {
            StartOver(seed);
            await _nowPlaying.PlayNowAsync(Tracks(Ten), 4);
            await ShuffleAsync();
            Assert.Equal("E1", Playing);
            Assert.Equal(Ten, List);

            var played = await PlayOnAsync();
            Assert.Equal(Ten.Except(["E1"]), played.Order());
            orders.Add(string.Join(" ", played));
        }

        Assert.NotEqual(orders[0], orders[1]);
        Assert.Equal(orders[0], orders[2]);
    }

    /// <summary>Tags Tracks to be kept in sequence, as nothing in Kitara does yet.</summary>
    private void KeepInSequence(params string[] titles)
    {
        Execute($"UPDATE track SET f{(int)FieldCode.KeepTracksInSequence} = 1 WHERE id IN ({string.Join(",", Tracks(titles).Select(track => track.Value))})");
    }

    /// <summary>The titles as runs of the same album: "A1 A2", "C1"...</summary>
    private static List<string> Runs(IEnumerable<string> titles)
    {
        var runs = new List<string>();
        foreach (var title in titles)
        {
            if (runs.Count > 0 && runs[^1][0] == title[0]) runs[^1] += " " + title;
            else runs.Add(title);
        }

        return runs;
    }

    [Fact]
    public async Task Without_repeat_playback_ends_with_the_order_and_with_repeat_all_a_new_one_follows()
    {
        await AddAsync(Ten);
        await _nowPlaying.PlayNowAsync(Tracks(Ten), 0);
        await ShuffleAsync();
        var last = (await PlayOnAsync())[^1];
        Assert.Null(_nowPlaying.Current.Next);
        Assert.Equal(last, await NextAsync());

        _nowPlaying.SetRepeat(RepeatMode.All);
        await SettleAsync();
        var second = await PlayOnAsync(10);
        var third = await PlayOnAsync(10);

        Assert.Equal(Ten, second.Order());
        Assert.Equal(Ten, third.Order());
        Assert.NotEqual(last, second[0]);
        Assert.NotEqual(second[^1], third[0]);
        Assert.NotEqual(second, third);

        // The new order did not lose what played before it.
        Assert.Equal(third[^2], await PreviousAsync());
        for (var i = 7; i >= 0; i--) Assert.Equal(third[i], await PreviousAsync());
        Assert.Equal(second[^1], await PreviousAsync());
    }

    [Fact]
    public async Task Going_back_into_the_order_before_leaves_every_other_entry_to_play_once()
    {
        await AddAsync("A1", "B1", "C1", "D1", "X1");
        await _nowPlaying.PlayNowAsync(Tracks("A1", "B1", "C1", "D1"), 0);
        await ShuffleAsync();
        _nowPlaying.SetRepeat(RepeatMode.All);
        await _nowPlaying.QueueNextAsync(Tracks("X1"));
        await PlayOnAsync(6); // the last two are of the new order

        for (var back = 0; back < 6; back++)
        {
            await PreviousAsync();
            Assert.Equal(List.Except([Playing!]).Order(), _nowPlaying.Current.Upcoming.Select(entry => TitleOf(entry)!).Order());
        }

        Assert.Equal("A1", Playing);
        Assert.Equal(["X1"], _nowPlaying.Current.Queued.Select(TitleOf)); // was queued when it played
        Assert.Equal(["B1", "C1", "D1", "X1"], (await PlayOnAsync(4)).Order());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Removing_the_first_of_a_new_order_does_not_have_the_last_of_the_order_before_play_twice(bool stopped)
    {
        await AddAsync("A1", "B1", "C1", "D1");
        await _nowPlaying.PlayNowAsync(Tracks("A1", "B1", "C1", "D1"), 0);
        await ShuffleAsync();
        _nowPlaying.SetRepeat(RepeatMode.All);
        await SettleAsync();
        await PlayOnAsync(4);
        if (stopped) _nowPlaying.Stop();

        _nowPlaying.Remove([_nowPlaying.Current.Playing!.Entry.Id]);
        await SettleAsync();

        Assert.Equal(stopped ? 2 : 1, _nowPlaying.Current.Upcoming.Count);
        Assert.DoesNotContain(_nowPlaying.Current.Playing!.Entry, _nowPlaying.Current.Upcoming);
        Assert.Equal(3, List.Length);
        await PlayOnAsync(6);
    }

    [Fact]
    public async Task Removing_the_playing_entry_uses_up_the_queued_one_that_starts_also_when_that_played_last_before_it()
    {
        await AddAsync("A1", "B1", "C1");
        for (var seed = 1; seed <= 20; seed++)
        {
            StartOver(seed);
            await _nowPlaying.PlayNowAsync(Tracks("A1", "B1"), 0);
            await ShuffleAsync();
            _nowPlaying.SetRepeat(RepeatMode.All);
            await _nowPlaying.QueueNextAsync(Tracks("C1"));
            await PlayOnAsync(2);
            Assert.Equal("B1", Playing);
            // C has played before B, and in some of the new orders comes right after it: going back from it queues it again.
            if (await NextAsync() != "C1") continue;
            Assert.Equal("B1", await PreviousAsync());

            _nowPlaying.Remove([_nowPlaying.Current.Playing!.Entry.Id]);
            await SettleAsync();

            Assert.Equal("C1", Playing);
            Assert.Empty(_nowPlaying.Current.Queued);
            Assert.DoesNotContain(_nowPlaying.Current.Playing!.Entry, _nowPlaying.Current.Upcoming);
            return;
        }

        Assert.Fail("no order began with C");
    }

    [Fact]
    public async Task Removing_the_stopped_entry_leaves_the_queue_as_it_is_also_with_the_one_that_played_before_it_queued()
    {
        await AddAsync("A1", "B1", "C1", "D1");
        for (var seed = 1; seed <= 20; seed++)
        {
            StartOver(seed);
            await _nowPlaying.PlayNowAsync(Tracks("A1", "B1"), 0);
            await ShuffleAsync();
            _nowPlaying.SetRepeat(RepeatMode.All);
            await _nowPlaying.QueueNextAsync(Tracks("C1"));
            await PlayOnAsync(2);
            if (await NextAsync() != "C1") continue; // as above
            await PreviousAsync();
            await _nowPlaying.QueueNextAsync(Tracks("D1"));
            _nowPlaying.Move([_nowPlaying.Current.Queued[^1].Id], null, inUpcoming: true);
            await SettleAsync();
            Assert.Equal(["D1", "C1"], _nowPlaying.Current.Queued.Select(TitleOf));

            _nowPlaying.Stop();
            _nowPlaying.Remove([_nowPlaying.Current.Playing!.Entry.Id]);
            await SettleAsync();

            Assert.Equal(["D1", "C1"], _nowPlaying.Current.Queued.Select(TitleOf));
            Assert.DoesNotContain(_nowPlaying.Current.Playing?.Entry, _nowPlaying.Current.Upcoming); // it is where it is queued, and not where playback is
            _nowPlaying.Play();
            await SettleAsync();
            if (Playing != "D1") Assert.Equal("D1", await NextAsync());
            Assert.Equal("C1", await NextAsync());
            return;
        }

        Assert.Fail("no order began with C");
    }

    [Fact]
    public async Task Play_after_a_stop_keeps_what_is_queued_or_selected_though_the_next_order_begins_with_the_same_entry()
    {
        await AddAsync("A1", "B1", "C1");
        await _nowPlaying.PlayNowAsync(Tracks("A1"), 0);
        await ShuffleAsync();
        _nowPlaying.SetRepeat(RepeatMode.All);
        await SettleAsync();
        Assert.Equal("A1", TitleOf(_nowPlaying.Current.Next));
        await _nowPlaying.QueueNextAsync(Tracks("B1"));
        _nowPlaying.FollowCursor(_tracks["C1"]);

        _nowPlaying.Stop();
        _nowPlaying.Play();
        await SettleAsync();

        Assert.Equal("A1", Playing);
        Assert.Equal(["B1", "C1"], await PlayOnAsync(2));
    }

    [Fact]
    public async Task A_new_order_starts_by_itself_at_the_end_of_the_last_with_repeat_all()
    {
        await AddAsync("A1", "B1");
        await _nowPlaying.PlayNowAsync(Tracks("A1", "B1"), 0);
        await ShuffleAsync();
        _nowPlaying.SetRepeat(RepeatMode.All);

        var played = new List<string>();
        PlayOut(
            _nowPlaying,
            () =>
            {
                if (Playing != played.LastOrDefault()) played.Add(Playing!);
                return played.Count == 4;
            },
            "two orders have played");

        Assert.Equal(["A1", "B1", "A1", "B1"], played);
    }

    [Fact]
    public async Task Queued_entries_play_in_order_and_queue_last_plays_after_all_that_remain()
    {
        await AddAsync([.. Ten, "K1", "X1", "Y1", "Z1"]);
        await _nowPlaying.PlayNowAsync(Tracks([.. Ten, "K1"]), 0);
        await ShuffleAsync();
        await _nowPlaying.QueueLastAsync(Tracks("Z1")); // ten remain
        await _nowPlaying.QueueNextAsync(Tracks("X1"));
        await _nowPlaying.QueueNextAsync(Tracks("Y1"));

        var played = await PlayOnAsync();

        Assert.Equal(["X1", "Y1"], played[..2]);
        Assert.Equal([.. Ten[1..], "K1"], played[2..12].Order());
        Assert.Equal(["Z1"], played[12..]);
    }

    [Fact]
    public async Task Queue_next_goes_after_everything_queued_also_what_was_queued_before_the_playing_entry_started()
    {
        await AddAsync("A1", "B1", "W1", "X1", "Y1", "Z1");
        await _nowPlaying.PlayNowAsync(Tracks("A1", "B1"), 0);
        await ShuffleAsync();
        await _nowPlaying.QueueNextAsync(Tracks("X1", "Y1"));
        Assert.Equal("X1", await NextAsync());
        await _nowPlaying.QueueNextAsync(Tracks("W1"));

        await ShuffleAsync(on: false);
        await _nowPlaying.QueueNextAsync(Tracks("Z1"));

        Assert.Equal(["Y1", "W1", "Z1", "B1"], await PlayOnAsync());
    }

    [Fact]
    public async Task Queue_next_and_play_starts_at_once_and_leaves_what_was_queued_and_the_rest_to_play()
    {
        await AddAsync([.. Ten, "X1", "Y1", "Z1"]);
        await _nowPlaying.PlayNowAsync(Tracks(Ten), 0);
        await ShuffleAsync();
        await _nowPlaying.QueueNextAsync(Tracks("Z1"));

        await _nowPlaying.QueueNextAndPlayAsync(Tracks("X1", "Y1"));

        Assert.Equal("X1", Playing);
        var played = await PlayOnAsync();
        Assert.Equal(["Y1", "Z1"], played[..2]);
        Assert.Equal(Ten[1..], played[2..].Order());
    }

    [Fact]
    public async Task Entries_queued_before_shuffle_play_first_and_only_once()
    {
        await AddAsync([.. Ten, "X1"]);
        await _nowPlaying.PlayNowAsync(Tracks(Ten), 0);
        await _nowPlaying.QueueNextAsync(Tracks("X1"));
        await ShuffleAsync();

        var played = await PlayOnAsync();

        Assert.Equal("X1", played[0]);
        Assert.Equal(Ten[1..], played[1..].Order());
    }

    [Fact]
    public async Task With_shuffle_turned_off_the_playing_entry_is_not_upcoming_though_a_queued_one_before_it_in_the_list_is()
    {
        await AddAsync("A1", "B1", "C1", "X1");
        await _nowPlaying.PlayNowAsync(Tracks("A1", "B1", "C1"), 2);
        await ShuffleAsync();
        await _nowPlaying.QueueNextAsync(Tracks("X1"));
        _nowPlaying.Move([_nowPlaying.Current.Queued[0].Id], after: null);
        await SettleAsync();
        Assert.Equal(["X1", "A1", "B1", "C1"], List);

        await ShuffleAsync(on: false);

        Assert.Equal(["X1", "A1", "B1"], _nowPlaying.Current.Upcoming.Select(TitleOf));
        Assert.Equal(["X1", "A1", "B1"], await PlayOnAsync(3));
    }

    [Fact]
    public async Task Queue_album_next_queues_only_the_album_when_shuffled()
    {
        await AddAsync("A1", "A2", "B1", "B2");
        await _nowPlaying.PlayNowAsync(Tracks("A1", "A2"), 0);
        await ShuffleAsync();

        await _nowPlaying.QueueAlbumNextAsync(_tracks["B2"]);

        Assert.Equal(["B1", "B2", "A2"], await PlayOnAsync());
    }

    [Fact]
    public async Task Previous_goes_back_through_what_played_and_next_forward_again()
    {
        await AddAsync([.. Ten, "X1"]);
        await _nowPlaying.PlayNowAsync(Tracks(Ten), 5);
        await ShuffleAsync();
        await _nowPlaying.QueueNextAsync(Tracks("X1"));
        List<string> played = ["F1", .. await PlayOnAsync(5)];

        for (var i = 4; i >= 0; i--) Assert.Equal(played[i], await PreviousAsync());
        Assert.Equal("F1", await PreviousAsync()); // nothing played before it

        Assert.Equal(played[1..], await PlayOnAsync(5));
        Assert.Equal(5, (await PlayOnAsync()).Count);
    }

    [Fact]
    public async Task Turning_shuffle_off_goes_on_in_list_order_from_the_playing_entry()
    {
        await AddAsync(Ten);
        await _nowPlaying.PlayNowAsync(Tracks(Ten), 0);
        await ShuffleAsync();
        var playing = await NextAsync();

        await ShuffleAsync(on: false);

        Assert.Equal(playing, Playing);
        Assert.Equal(Ten.SkipWhile(title => title != playing).Skip(1), await PlayOnAsync());
    }

    [Fact]
    public async Task Play_now_with_shuffle_on_starts_the_chosen_entry_and_shuffles_the_others()
    {
        await AddAsync(Ten);
        await ShuffleAsync();

        await _nowPlaying.PlayNowAsync(Tracks(Ten), 3);

        Assert.Equal("D1", Playing);
        Assert.Equal(Ten, List);
        var played = await PlayOnAsync();
        Assert.Equal(Ten.Except(["D1"]), played.Order());
        Assert.NotEqual(played, played.Order());
    }

    [Fact]
    public async Task A_file_that_cannot_play_is_passed_over()
    {
        await AddAsync(Ten);
        File.Delete(Path.Combine(_music, "B1.mp3"));
        await _nowPlaying.PlayNowAsync(Tracks(Ten), 0);
        await ShuffleAsync();

        var played = new List<string>();
        for (var i = 0; i < 8; i++) played.Add(await NextAsync());

        Assert.Equal(Ten[2..], played.Order());
    }

    [Fact]
    public async Task By_album_plays_each_album_by_disc_and_track_number_after_the_rest_of_the_playing_one()
    {
        string[] listed = ["B2", "A21", "C3", "A12", "B1", "D1", "C1", "D3", "A11", "B3", "D2", "C2"];
        await AddAsync(listed);
        _nowPlaying.SetShuffleSettings(new ShuffleSettings(ShuffleBy.Album));
        await _nowPlaying.PlayNowAsync(Tracks(listed), 0); // B2
        await ShuffleAsync();

        var played = await PlayOnAsync();

        Assert.Equal("B3", played[0]);
        Assert.Contains("B1", played); // at a random place, as it comes before the playing one
        Assert.Equal(["A11 A12 A21", "C1 C2 C3", "D1 D2 D3"], Runs(played).Where(run => run[0] != 'B').Order());
    }

    [Fact]
    public async Task By_album_with_shuffled_album_tracks_keeps_each_album_together_in_random_order()
    {
        await AddAsync(Albums);
        _nowPlaying.SetShuffleSettings(new ShuffleSettings(ShuffleBy.Album, ShuffleAlbumTracks: true));
        await _nowPlaying.PlayNowAsync(Tracks(Albums), 4); // B2
        await ShuffleAsync();

        var runs = Runs(await PlayOnAsync());

        Assert.Equal(4, runs.Count);
        Assert.Equal(["B1", "B3"], runs[0].Split(' ').Order());
        Assert.All(runs[1..], run => Assert.Equal(3, run.Split(' ').Length));
        Assert.Contains(runs[1..], run => !run.Split(' ').SequenceEqual(run.Split(' ').Order()));
    }

    [Fact]
    public async Task With_something_queued_the_rest_of_the_playing_album_is_picked_like_any_other()
    {
        await AddAsync([.. Albums, "X1"]);
        var second = new HashSet<char>();
        for (var seed = 0; seed < 8; seed++)
        {
            StartOver(seed);
            _nowPlaying.SetShuffleSettings(new ShuffleSettings(ShuffleBy.Album));
            await _nowPlaying.PlayNowAsync(Tracks(Albums), 0);
            await _nowPlaying.QueueNextAsync(Tracks("X1"));
            await ShuffleAsync();

            var runs = Runs(await PlayOnAsync());
            Assert.Equal("X1", runs[0]);
            Assert.Equal(["A2 A3", "B1 B2 B3", "C1 C2 C3", "D1 D2 D3"], runs[1..].Order());
            second.Add(runs[1][0]);
        }

        Assert.True(second.Count > 1);
    }

    [Fact]
    public async Task By_track_an_albums_tracks_kept_in_sequence_play_together_in_order()
    {
        await AddAsync(Albums);
        KeepInSequence("A1", "A2", "B3", "B2", "B1");
        await _nowPlaying.PlayNowAsync(Tracks(Albums), 6); // C1, not kept
        await ShuffleAsync();
        var played = string.Join(" ", await PlayOnAsync());
        Assert.Contains("A1 A2", played);
        Assert.Contains("B1 B2 B3", played);
        Assert.DoesNotContain("C2 C3 D1 D2 D3", played);

        // From inside a sequence, the rest of it comes first.
        await _nowPlaying.PlayNowAsync(Tracks(Albums), 4);
        Assert.Equal("B3", await NextAsync());
    }

    [Fact]
    public async Task New_settings_order_what_is_left_again()
    {
        await AddAsync(Albums);
        await _nowPlaying.PlayNowAsync(Tracks(Albums), 0);
        await ShuffleAsync();
        List<string> played = ["A1", .. await PlayOnAsync(3)];

        _nowPlaying.SetShuffleSettings(new ShuffleSettings(ShuffleBy.Album));
        await SettleAsync();
        Assert.Equal(played[^1], Playing);
        var rest = await PlayOnAsync();

        Assert.Equal(Albums.Except(played), rest.Order());
        // Every album but the playing one, whose earlier Tracks may come later, is in one piece.
        Assert.All(Runs(rest).Where(run => run[0] != played[^1][0]).CountBy(run => run[0]), album => Assert.Equal(1, album.Value));
    }

    [Fact]
    public async Task Repeat_all_goes_round_a_single_album_that_is_shuffled_without_getting_stuck()
    {
        await AddAsync("A1", "A2", "A3");
        _nowPlaying.SetShuffleSettings(new ShuffleSettings(ShuffleBy.Album, ShuffleAlbumTracks: true));
        await _nowPlaying.PlayNowAsync(Tracks("A1", "A2", "A3"), 0);
        await ShuffleAsync();
        _nowPlaying.SetRepeat(RepeatMode.All);
        await SettleAsync();
        await PlayOnAsync(2);

        for (var round = 0; round < 10; round++) Assert.Equal(["A1", "A2", "A3"], (await PlayOnAsync(3)).Order());
    }

    [Fact]
    public async Task Album_jumps_follow_the_random_order_and_what_played()
    {
        await AddAsync(Albums);
        _nowPlaying.SetShuffleSettings(new ShuffleSettings(ShuffleBy.Album));
        await _nowPlaying.PlayNowAsync(Tracks(Albums), 1); // A2
        await ShuffleAsync();

        _nowPlaying.NextAlbum();
        await SettleAsync();
        var second = Playing!;
        Assert.NotEqual('A', second[0]);
        Assert.Equal('1', second[1]);
        await NextAsync();

        _nowPlaying.PreviousAlbum(); // to the first of the album in the list, which did not play
        await SettleAsync();
        Assert.Equal("A1", Playing);

        // It took the place of the one that played: nothing played before it, and the rest follows.
        Assert.Equal("A1", await PreviousAsync());
        Assert.Equal(["A2", second, second[0] + "2", second[0] + "3"], await PlayOnAsync(4));
    }

    [Fact]
    public async Task Next_album_to_a_queued_entry_keeps_the_rest_of_the_order_with_repeat_all()
    {
        await AddAsync([.. Ten, "K1", "L1"]);
        for (var seed = 0; seed < 5; seed++)
        {
            StartOver(seed);
            await _nowPlaying.PlayNowAsync(Tracks(Ten), 0);
            await ShuffleAsync();
            _nowPlaying.SetRepeat(RepeatMode.All);
            await _nowPlaying.QueueNextAsync(Tracks("K1", "L1"));
            string[] upcoming = [.. _nowPlaying.Current.Upcoming.Select(entry => TitleOf(entry)!)];

            _nowPlaying.NextAlbum();
            await SettleAsync();

            Assert.Equal("K1", Playing);
            Assert.Equal(upcoming[1..], _nowPlaying.Current.Upcoming.Select(TitleOf));
            Assert.Equal(upcoming[1..], await PlayOnAsync(upcoming.Length - 1));
            Assert.NotEqual(upcoming[^1], TitleOf(_nowPlaying.Current.Next)); // the new order does not begin with what just played
        }
    }

    [Fact]
    public async Task Play_shuffled_puts_the_list_itself_in_random_order_and_leaves_shuffle_as_it_is()
    {
        await AddAsync(Ten);

        await _nowPlaying.PlayShuffledAsync(Tracks(Ten), first: 7);
        Assert.Equal("H1", Playing);
        Assert.Equal("H1", List[0]);
        Assert.Equal(Ten, List.Order());
        Assert.NotEqual(Ten, List);
        Assert.False(_nowPlaying.Current.IsShuffled);
        Assert.Equal(List[1..], await PlayOnAsync());

        var starts = new HashSet<string>();
        for (var i = 0; i < 10; i++)
        {
            await _nowPlaying.PlayShuffledAsync(Tracks(Ten));
            Assert.Equal(List[0], Playing);
            starts.Add(Playing!);
        }

        Assert.True(starts.Count > 1);
    }

    [Fact]
    public async Task Play_library_shuffled_plays_every_track_as_the_shuffle_settings_say()
    {
        await AddAsync(Albums);
        _nowPlaying.SetShuffleSettings(new ShuffleSettings(ShuffleBy.Album));

        var orders = new HashSet<string>();
        for (var i = 0; i < 5; i++)
        {
            await _nowPlaying.PlayLibraryShuffledAsync();

            Assert.Equal(["A1 A2 A3", "B1 B2 B3", "C1 C2 C3", "D1 D2 D3"], Runs(List).Order());
            Assert.Equal(List[0], Playing);
            orders.Add(string.Join(" ", List));
        }

        Assert.True(orders.Count > 1);
    }

    [Fact]
    public async Task Play_shuffled_without_tracks_changes_nothing()
    {
        await _nowPlaying.PlayLibraryShuffledAsync();
        await AddAsync("A1");
        await _nowPlaying.PlayNowAsync(Tracks("A1"), 0);

        await _nowPlaying.PlayShuffledAsync([]);
        await _nowPlaying.PlayShuffledAsync([new TrackId(long.MaxValue)], first: 0);

        Assert.Equal(["A1"], List);
        Assert.Equal(PlayerState.Playing, _nowPlaying.Current.State);
    }

    [Fact]
    public async Task Jump_to_random_with_shuffle_on_starts_a_new_order_of_every_track()
    {
        await AddAsync(Ten);
        await _nowPlaying.PlayNowAsync(Tracks(Ten), 0);
        await ShuffleAsync();

        await _nowPlaying.PlayRandomAsync(Tracks(Ten));

        Assert.NotEqual("A1", Playing);
        Assert.Equal(Ten, List);
        Assert.Equal(Ten.Except([Playing!]), (await PlayOnAsync()).Order());
    }
}
