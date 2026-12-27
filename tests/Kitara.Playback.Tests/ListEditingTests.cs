using Kitara.Audio;
using Kitara.Audio.Tests;
using Kitara.Fields;
using Kitara.Library;
using Kitara.Tags;
using Kitara.Tags.Tests;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Playback.Tests;

/// <summary>
/// Removing, moving and clearing <b>Entries</b> of the <b>Now Playing list</b>, taking them out of the
/// queue, and Undo, in list order and shuffled: through the public interface, with the real player over
/// capture output and a real <b>Library</b> in a temporary folder.
/// </summary>
public sealed class ListEditingTests : IDisposable
{
    private static readonly string[] Titles = ["A", "B", "C", "D", "E", "F", "G", "H"];

    private readonly string _folder = TestMedia.TempFolder();
    private readonly CaptureAudioOutput _capture = new();
    private readonly AudioEngine _engine;
    private readonly Player _player;
    private readonly SqliteLibrary _library;
    private readonly Dictionary<string, TrackId> _tracks = [];
    private readonly Dictionary<TrackId, string> _titles = [];
    private NowPlaying _nowPlaying;

    public ListEditingTests()
    {
        _engine = new AudioEngine(_capture, NullLogger<AudioEngine>.Instance);
        _player = new Player(_engine, NullLogger<Player>.Instance);
        _library = SqliteLibrary.Open(Path.Combine(_folder, "library"), new TagReader(), NullLogger<SqliteLibrary>.Instance);
        _nowPlaying = Start(1);

        var music = Directory.CreateDirectory(Path.Combine(_folder, "music")).FullName;
        foreach (var title in Titles) TaggedMedia.Mp3(music, title + ".mp3", new TestTags(Title: title, Artist: "Artist"));
        _library.ScanAsync([music]).GetAwaiter().GetResult();
        var list = _library.ReadTrackListAsync(new TrackListQuery([FieldCode.Title])).GetAwaiter().GetResult();
        for (var row = 0; row < list.Count; row++)
        {
            var title = list.Value(row, FieldCode.Title).Text!;
            _tracks[title] = list.TrackAt(row);
            _titles[list.TrackAt(row)] = title;
        }
    }

    public void Dispose()
    {
        _nowPlaying.Dispose();
        _player.Dispose();
        _engine.Dispose();
        _capture.Dispose();
        _library.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    private NowPlaying Start(int seed) => new(_player, _library, NullLogger<NowPlaying>.Instance, new Random(seed));

    private TrackId[] Tracks(string titles) => [.. titles.Select(title => _tracks[title.ToString()])];

    private string TitleOf(Entry entry) => _titles[entry.Track!.Value];

    private string Titled(IEnumerable<Entry> entries) => string.Concat(entries.Select(TitleOf));

    private NowPlayingSnapshot Now => _nowPlaying.Current;

    private string List => Titled(Now.Entries);

    private string Queued => Titled(Now.Queued);

    private string Upcoming => Titled(Now.Upcoming);

    private string? Playing => Now.Playing is { } playing ? TitleOf(playing.Entry) : null;

    private int? PlayingIndex => Now.Playing is { } playing && Now.Entries.ToList().FindIndex(entry => entry.Id == playing.Entry.Id) is >= 0 and var index ? index : null;

    /// <summary>The Entries with the given titles; the first of each.</summary>
    private EntryId[] Ids(string titles) => [.. titles.Select(title => Now.Entries.First(entry => TitleOf(entry) == title.ToString()).Id)];

    private EntryId Id(char title) => Ids(title.ToString())[0];

    /// <summary>Runs <paramref name="command"/> and waits until it, and everything asked before, has run.</summary>
    private Task DoAsync(Action command)
    {
        command();
        return _nowPlaying.QueueLastAsync([]);
    }

    private Task PlayAsync(string titles, char start) => _nowPlaying.PlayNowAsync(Tracks(titles), titles.IndexOf(start, StringComparison.Ordinal));

    private Task QueueNextAsync(string titles) => _nowPlaying.QueueNextAsync(Tracks(titles));

    private Task ShuffleAsync() => DoAsync(() => _nowPlaying.SetShuffle(true));

    private Task UndoAsync() => DoAsync(_nowPlaying.Undo);

    /// <summary>Takes what plays from the output until <paramref name="until"/> holds.</summary>
    private void PlayOut(Func<bool> until, string what)
    {
        var buffer = new float[4800 * 2];
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!until())
        {
            Assert.True(DateTime.UtcNow < deadline, $"timed out waiting until {what}");
            if (_capture.Drain(buffer) == 0) Thread.Sleep(1);
        }
    }

    // ------------------------------------------------------------------ remove

    [Fact]
    public async Task Removing_other_entries_leaves_the_playing_one_playing_at_its_new_place()
    {
        await PlayAsync("ABCDE", 'C');
        var playing = Now.Playing;

        await DoAsync(() => _nowPlaying.Remove(Ids("AD")));

        Assert.Equal("BCE", List);
        Assert.Same(playing, Now.Playing);
        Assert.Equal(PlayerState.Playing, Now.State);
        Assert.Equal("E", Upcoming);
        Assert.Equal(new ListChange(ListChangeKind.Remove, 2), Now.LastChange);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Removing_the_playing_entry_starts_the_next_also_while_paused(bool paused)
    {
        await PlayAsync("ABCD", 'B');
        if (paused) await DoAsync(_nowPlaying.Pause);

        await DoAsync(() => _nowPlaying.Remove(Ids("BC")));

        Assert.Equal("AD", List);
        Assert.Equal("D", Playing);
        Assert.Equal(PlayerState.Playing, Now.State);
        Assert.Equal(1, PlayingIndex);
    }

    [Fact]
    public async Task Removing_the_playing_entry_starts_a_queued_one_first()
    {
        await PlayAsync("ABC", 'A');
        await QueueNextAsync("DE");

        await DoAsync(() => _nowPlaying.Remove(Ids("AD")));

        Assert.Equal("E", Playing);
        Assert.Equal("BC", Upcoming);
    }

    [Fact]
    public async Task Removing_the_playing_entry_with_nothing_after_it_stops_at_the_one_before()
    {
        await PlayAsync("ABC", 'C');

        await DoAsync(() => _nowPlaying.Remove(Ids("C")));

        Assert.Equal(PlayerState.Stopped, Now.State);
        Assert.Equal("B", Playing);
        await DoAsync(_nowPlaying.Play);
        Assert.Equal((PlayerState.Playing, "B"), (Now.State, Playing));

        await DoAsync(() => _nowPlaying.Remove(Ids("AB")));
        Assert.Empty(Now.Entries);
        Assert.Null(Now.Playing);
        Assert.Equal(PlayerState.NoFile, Now.State);
    }

    [Theory]
    [InlineData(false, "A")]
    [InlineData(true, "C")]
    public async Task Removing_the_playing_entry_while_stopped_starts_nothing(bool inUpcoming, string playing)
    {
        await PlayAsync("ABC", 'B');
        await DoAsync(_nowPlaying.Stop);

        await DoAsync(() => _nowPlaying.Remove(Ids("B"), inUpcoming));

        Assert.Equal((PlayerState.Stopped, playing), (Now.State, Playing));
        Assert.Equal("AC", List);
    }

    [Fact]
    public async Task Removing_the_playing_entry_while_shuffled_goes_on_in_the_random_order_and_keeps_the_way_back()
    {
        await PlayAsync("ABCDEFGH", 'A');
        await ShuffleAsync();
        var order = Upcoming;
        await DoAsync(_nowPlaying.Next);

        await DoAsync(() => _nowPlaying.Remove(Ids(order[..1])));

        Assert.Equal(order[1..2], Playing);
        Assert.Equal(order[2..], Upcoming);
        await DoAsync(_nowPlaying.Previous);
        Assert.Equal("A", Playing);
    }

    [Fact]
    public async Task Removing_the_entry_to_stop_after_clears_that()
    {
        await PlayAsync("ABC", 'A');
        await DoAsync(() => _nowPlaying.SetStopAfter(Id('B')));
        Assert.Equal(Id('B'), Now.StopAfter);

        await DoAsync(() => _nowPlaying.Remove(Ids("B")));

        Assert.Null(Now.StopAfter);
        Assert.Equal("C", TitleOf(Now.Next!));
    }

    [Fact]
    public async Task Queue_next_goes_behind_what_is_left_of_the_queued_entries()
    {
        await PlayAsync("AB", 'A');
        await QueueNextAsync("CDE");
        await DoAsync(() => _nowPlaying.Remove(Ids("D")));

        await QueueNextAsync("F");

        Assert.Equal("ACEFB", List);
        Assert.Equal("CEF", Queued);
    }

    // ------------------------------------------------------------------ queue

    [Fact]
    public async Task An_entry_removed_from_the_queue_stays_where_it_is_as_an_ordinary_one()
    {
        await PlayAsync("AB", 'A');
        await QueueNextAsync("CD");
        var change = Now.LastChange;

        await DoAsync(() => _nowPlaying.RemoveFromQueue(Ids("DB")));

        Assert.Equal(("ACDB", "C", "CDB"), (List, Queued, Upcoming));
        Assert.Equal(change, Now.LastChange);
        await DoAsync(() => _nowPlaying.RemoveFromQueue(Ids("C")));
        Assert.Equal(("", "CDB"), (Queued, Upcoming));
    }

    [Fact]
    public async Task An_entry_removed_from_the_queue_while_shuffled_plays_after_all_others()
    {
        await PlayAsync("ABCD", 'A');
        await ShuffleAsync();
        var order = Upcoming;
        await QueueNextAsync("EF");

        await DoAsync(() => _nowPlaying.RemoveFromQueue(Ids("E")));

        Assert.Equal(("F", "F" + order + "E"), (Queued, Upcoming));
    }

    // ------------------------------------------------------------------ move

    [Theory]
    [InlineData("BD", 'E', "ACEBDF", 1)]
    [InlineData("BD", 'D', "ACBDEF", 1)] // after one that moves itself: behind what stays before it
    [InlineData("CF", null, "CFABDE", 0)]
    [InlineData("AB", 'F', "CDEFAB", 0)]
    public async Task Moved_entries_go_together_and_the_playing_one_plays_on(string moved, char? after, string list, int playing)
    {
        await PlayAsync("ABCDEF", 'C');
        var before = Now.Playing;

        await DoAsync(() => _nowPlaying.Move(Ids(moved), after is { } title ? Id(title) : null));

        Assert.Equal((list, playing), (List, PlayingIndex));
        Assert.Same(before, Now.Playing);
        Assert.Equal(list[(playing + 1)..], Upcoming);
        Assert.Equal(new ListChange(ListChangeKind.Move, 2), Now.LastChange);
    }

    [Fact]
    public async Task A_move_that_changes_nothing_is_nothing_to_undo()
    {
        await PlayAsync("ABC", 'A');
        var change = Now.LastChange;

        await DoAsync(() => _nowPlaying.Move(Ids("AB"), Id('A')));

        Assert.Equal(("ABC", change), (List, Now.LastChange));
    }

    // The list is A (playing), the Queued entries X Y, then B C.
    [Theory]
    [InlineData("Y", 'A', "AYXBC", "YX")]
    [InlineData("X", 'B', "AYBXC", "Y")]
    [InlineData("B", 'X', "AXBYC", "XBY")]
    [InlineData("C", 'A', "ACXYB", "CXY")]
    [InlineData("XY", 'C', "ABCXY", "")]
    [InlineData("A", 'B', "XYBAC", "")]
    public async Task With_shuffle_off_what_is_moved_plays_where_it_is_put_queued_or_not(string moved, char after, string list, string queued)
    {
        static string Real(string titles) => titles.Replace('X', 'E').Replace('Y', 'F');
        await PlayAsync("ABC", 'A');
        await QueueNextAsync("EF");

        await DoAsync(() => _nowPlaying.Move(Ids(Real(moved)), Id(Real(after.ToString())[0])));

        Assert.Equal((Real(list), Real(queued)), (List, Queued));
        var order = Real(list)[(PlayingIndex!.Value + 1)..];
        Assert.Equal(order, Upcoming);

        await UndoAsync();
        Assert.Equal(("AEFBC", "EF", "EFBC"), (List, Queued, Upcoming));
    }

    [Fact]
    public async Task Moving_in_the_list_while_shuffled_keeps_the_random_order_and_the_queue()
    {
        await PlayAsync("ABCDEF", 'A');
        await ShuffleAsync();
        await QueueNextAsync("GH");
        var order = Upcoming;

        await DoAsync(() => _nowPlaying.Move(Ids("GB"), Id('F')));

        Assert.Equal("AHCDEFGB", List);
        Assert.Equal(("GH", order), (Queued, Upcoming));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Moving_in_the_upcoming_entries_changes_what_plays_also_while_shuffled(bool shuffled)
    {
        await PlayAsync("ABCDEF", 'A');
        if (shuffled) await ShuffleAsync();
        await QueueNextAsync("GH");
        var before = (List, Queued, Upcoming);
        var order = Upcoming; // G H and five others

        await DoAsync(() => _nowPlaying.Move(Ids(order[5..6] + "A"), Id('G'), inUpcoming: true));
        Assert.Equal($"G{order[5]}H{order[2..5]}{order[6..]}", Upcoming);
        Assert.Equal($"G{order[5]}H", Queued);
        Assert.Equal(new ListChange(ListChangeKind.Move, 1), Now.LastChange);
        await UndoAsync();
        Assert.Equal(before, (List, Queued, Upcoming));

        await DoAsync(() => _nowPlaying.Move(Ids("GH"), Id(order[3]), inUpcoming: true));
        Assert.Equal($"{order[2..4]}GH{order[4..]}", Upcoming);
        Assert.Equal("", Queued);
        await UndoAsync();
        Assert.Equal(before, (List, Queued, Upcoming));

        await DoAsync(() => _nowPlaying.Move(Ids(order[4..5]), Id('A'), inUpcoming: true)); // the playing one: to the front
        Assert.Equal(order[4..5] + order[..4] + order[5..], Upcoming);
        await DoAsync(_nowPlaying.Next);
        await DoAsync(_nowPlaying.Next);
        Assert.Equal("G", Playing);
        await UndoAsync();
        Assert.Equal((before.List, "G"), (List, Playing));
        Assert.Equal(order[1..].Replace(order[4..5], ""), Upcoming.Replace(order[4..5], "")); // it has played, and in list order plays again
    }

    // ------------------------------------------------------------------ clear

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task After_clear_the_playing_track_plays_to_its_end_and_then_playback_stops(bool shuffled)
    {
        await PlayAsync("ABC", 'B');
        if (shuffled) await ShuffleAsync();
        await QueueNextAsync("D");

        await DoAsync(_nowPlaying.Clear);

        Assert.Equal((PlayerState.Playing, "B"), (Now.State, Playing));
        Assert.Empty(Now.Entries);
        Assert.Empty(Now.Queued);
        Assert.Empty(Now.Upcoming);
        Assert.Null(Now.Next);
        Assert.Equal(new ListChange(ListChangeKind.Clear, 4), Now.LastChange);
        PlayOut(() => Now.State != PlayerState.Playing, "it has ended");
        Assert.Equal(PlayerState.NoFile, Now.State);
        Assert.Null(Now.Playing);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_is_added_after_clear_follows_the_playing_track(bool shuffled)
    {
        await PlayAsync("ABC", 'B');
        if (shuffled) await ShuffleAsync();
        await DoAsync(_nowPlaying.Clear);

        await _nowPlaying.QueueLastAsync(Tracks("D"));
        await QueueNextAsync("E");

        Assert.Equal(("ED", "ED", "B"), (List, Upcoming, Playing));
        PlayOut(() => Playing == "E", "the queued one starts");
        await DoAsync(_nowPlaying.Previous); // B is not in the list
        Assert.Equal("E", Playing);
    }

    [Fact]
    public async Task A_cleared_track_can_be_the_one_to_stop_after_and_stopping_lets_go_of_it()
    {
        await PlayAsync("ABC", 'B');
        await DoAsync(_nowPlaying.Clear);
        await DoAsync(_nowPlaying.ToggleStopAfterCurrent);
        Assert.Equal(Now.Playing!.Entry.Id, Now.StopAfter);
        await _nowPlaying.QueueLastAsync(Tracks("D"));
        Assert.Null(Now.Next);

        _nowPlaying.Stop();
        PlayOut(() => Now.Playing is null, "nothing is the playing one");

        Assert.Null(Now.StopAfter);
        await DoAsync(_nowPlaying.Play);
        Assert.Equal((PlayerState.Playing, "D"), (Now.State, Playing));
    }

    [Fact]
    public async Task Clear_while_stopped_leaves_nothing()
    {
        await PlayAsync("ABC", 'B');
        await DoAsync(_nowPlaying.Stop);

        await DoAsync(_nowPlaying.Clear);

        Assert.Null(Now.Playing);
        Assert.Equal(PlayerState.NoFile, Now.State);
        await UndoAsync();
        Assert.Equal(("ABC", "B", 1), (List, Playing, PlayingIndex));
        Assert.Equal(PlayerState.Stopped, Now.State);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Clear_before_removes_what_comes_before_the_first_chosen_entry(bool shuffled)
    {
        await PlayAsync("ABCDE", 'C');
        if (shuffled) await ShuffleAsync();
        await DoAsync(() => _nowPlaying.ClearBefore(Ids("DB")));
        Assert.Equal(("BCDE", "C"), (List, Playing));
        Assert.Equal(new ListChange(ListChangeKind.Replace, 4), Now.LastChange);
        await DoAsync(() => _nowPlaying.ClearBefore(Ids("B")));
        Assert.Equal(4, Now.LastChange!.Count); // nothing came before it

        await DoAsync(() => _nowPlaying.ClearBefore(Ids("D")));

        Assert.Equal(("DE", "C", null), (List, Playing, PlayingIndex));
        Assert.Equal(["D", "E"], Upcoming.Select(title => title.ToString()).Order());
        await UndoAsync();
        Assert.Equal(("BCDE", "C", 1), (List, Playing, PlayingIndex));
    }

    // ------------------------------------------------------------------ undo

    [Fact]
    public async Task Undo_brings_back_the_list_and_the_playing_index_once()
    {
        await PlayAsync("ABCD", 'C');
        Assert.Equal(2, PlayingIndex);
        await DoAsync(() => _nowPlaying.Remove(Ids("AB")));
        Assert.Equal(0, PlayingIndex);
        var playing = Now.Playing;

        await UndoAsync();

        Assert.Equal(("ABCD", 2), (List, PlayingIndex));
        Assert.Same(playing!.Entry, Now.Playing!.Entry);
        Assert.Equal(PlayerState.Playing, Now.State);
        Assert.Null(Now.LastChange);
        var snapshot = Now;
        await UndoAsync();
        Assert.Same(snapshot.Entries, Now.Entries);
        Assert.Equal("ABCD", List);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Undo_after_the_playing_entry_was_removed_keeps_what_plays_now(bool shuffled)
    {
        await PlayAsync("ABCDE", 'B');
        if (shuffled) await ShuffleAsync();
        var order = Upcoming;
        await DoAsync(() => _nowPlaying.Remove(Ids("B")));
        Assert.Equal(order[..1], Playing);

        await UndoAsync();

        Assert.Equal(("ABCDE", order[..1], order[1..]), (List, Playing, Upcoming));
        await DoAsync(_nowPlaying.Previous);
        Assert.Equal("B", Playing);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Undo_after_clear_brings_everything_back_in_the_same_order_but_nothing_queued(bool shuffled)
    {
        await PlayAsync("ABCDE", 'A');
        if (shuffled) await ShuffleAsync();
        await DoAsync(_nowPlaying.Next);
        var (playing, order) = (Playing, Upcoming);
        await QueueNextAsync("F");
        await DoAsync(_nowPlaying.Clear);

        await UndoAsync();

        Assert.Equal((playing, ""), (Playing, Queued));
        Assert.Equal(6, Now.Entries.Count);
        Assert.Equal(shuffled ? order + "F" : "F" + order, Upcoming);
        await DoAsync(_nowPlaying.Previous);
        Assert.Equal("A", Playing);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Undo_of_each_way_to_add_takes_the_added_entries_out(bool shuffled)
    {
        await PlayAsync("ABC", 'A');
        if (shuffled) await ShuffleAsync();
        await QueueNextAsync("D");
        var before = (List, Queued, Upcoming);

        await QueueNextAsync("EF");
        Assert.Equal(new ListChange(ListChangeKind.Add, 2), Now.LastChange);
        await UndoAsync();
        Assert.Equal(before, (List, Queued, Upcoming));

        await _nowPlaying.QueueLastAsync(Tracks("EFG"));
        Assert.Equal(new ListChange(ListChangeKind.Add, 3), Now.LastChange);
        await UndoAsync();
        Assert.Equal(before, (List, Queued, Upcoming));

        // What was added plays on; the list goes on as it would have.
        await _nowPlaying.QueueNextAndPlayAsync(Tracks("H"));
        await UndoAsync();
        Assert.Equal(before, (List, Queued, Upcoming));
        Assert.Equal((PlayerState.Playing, "H", null), (Now.State, Playing, PlayingIndex));
        await DoAsync(_nowPlaying.Previous);
        Assert.Equal("A", Playing);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Undo_of_a_new_list_goes_on_where_the_old_one_was(bool shuffled)
    {
        await PlayAsync("ABCDE", 'A');
        if (shuffled) await ShuffleAsync();
        await DoAsync(_nowPlaying.Next);
        var before = (List, Upcoming);

        await PlayAsync("FG", 'F');
        Assert.Equal(new ListChange(ListChangeKind.Replace, 2), Now.LastChange);
        await UndoAsync();

        Assert.Equal(before, (List, Upcoming));
        Assert.Equal((PlayerState.Playing, "F"), (Now.State, Playing));
        PlayOut(() => Playing == before.Upcoming[..1], "the old list goes on");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Undo_of_a_new_list_with_the_same_track_playing_finds_it_in_the_old_one(bool shuffled)
    {
        await PlayAsync("ABCDEA", 'C');
        if (shuffled) await ShuffleAsync();
        var (id, order) = (Now.Playing!.Entry.Id, Upcoming);

        await PlayAsync("CF", 'C');
        await UndoAsync();
        Assert.Equal((id, order, PlayerState.Playing), (Now.Playing!.Entry.Id, Upcoming, Now.State));

        await PlayAsync("AF", 'A');
        await UndoAsync();
        Assert.Equal(("A", 5), (Playing, PlayingIndex)); // the last of several
    }

    [Fact]
    public async Task Undo_after_shuffle_was_turned_on_shuffles_the_list_that_comes_back()
    {
        await PlayAsync("ABCDE", 'B');
        await DoAsync(() => _nowPlaying.Remove(Ids("CD")));
        await ShuffleAsync();

        await UndoAsync();

        Assert.Equal(("ABCDE", "B"), (List, Playing));
        Assert.Equal("ACDE", string.Concat(Upcoming.Order()));
    }

    // ------------------------------------------------------------------ the Skip list

    private string Skipped => Titled(Now.Entries.Where(entry => Now.Skipped.Contains(entry.Id)));

    private Task ToggleSkipAsync(string titles) => DoAsync(() => _nowPlaying.ToggleSkip(Ids(titles)));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Undo_keeps_the_marks_of_entries_that_stayed_and_brings_the_others_back_without(bool shuffled)
    {
        await PlayAsync("ABCDEF", 'A');
        if (shuffled) await ShuffleAsync();
        await ToggleSkipAsync("BC");
        await DoAsync(() => _nowPlaying.Remove(Ids("CD")));
        Assert.Equal("B", Skipped);
        Assert.Single(Now.Skipped);
        await ToggleSkipAsync("E"); // no change to undo of its own

        await UndoAsync();

        Assert.Equal(("ABCDEF", "BE"), (List, Skipped));
        Assert.Equal("CDF", string.Concat(Upcoming.Order()));

        await DoAsync(_nowPlaying.Clear);
        Assert.Empty(Now.Skipped);
        await UndoAsync();
        Assert.Equal(("ABCDEF", ""), (List, Skipped));
    }

    [Fact]
    public async Task Removing_the_playing_entry_starts_the_next_that_is_not_skipped()
    {
        await PlayAsync("ABCD", 'A');
        await ToggleSkipAsync("BC");

        await DoAsync(() => _nowPlaying.Remove(Ids("A")));

        Assert.Equal(("BCD", "D"), (List, Playing));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_skipped_entry_among_the_upcoming_keeps_its_place_when_others_are_moved(bool shuffled)
    {
        await PlayAsync("ABCDEF", 'A');
        if (shuffled) await ShuffleAsync();
        await QueueNextAsync("GH");
        var order = Upcoming; // G H and five others
        await ToggleSkipAsync(order[3..4]);

        await DoAsync(() => _nowPlaying.Move(Ids(order[5..6]), Id('G'), inUpcoming: true));
        Assert.Equal(($"G{order[5]}H", $"G{order[5]}H{order[2]}{order[4]}{order[6]}"), (Queued, Upcoming));
        await ToggleSkipAsync(order[3..4]);
        Assert.Equal($"G{order[5]}H{order[2..5]}{order[6]}", Upcoming);

        await ToggleSkipAsync(order[3..4]);
        await UndoAsync();
        Assert.Equal(("GH", $"{order[..3]}{order[4..]}"), (Queued, Upcoming));
    }

    [Fact]
    public async Task A_skipped_entry_dropped_among_the_queued_ones_is_not_queued()
    {
        await PlayAsync("ABC", 'A');
        await QueueNextAsync("EF");
        await ToggleSkipAsync("B");

        await DoAsync(() => _nowPlaying.Move(Ids("B"), Id('E')));

        Assert.Equal(("AEBFC", "EF", "EFC", "B"), (List, Queued, Upcoming, Skipped));
        await DoAsync(() => _nowPlaying.Move(Ids("C"), Id('E'))); // the queue still plays in list order
        Assert.Equal(("AECBF", "ECF"), (List, Queued));
    }

    // ------------------------------------------------------------------ all together

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public async Task Any_mix_of_changes_keeps_the_list_the_queue_the_order_and_what_is_saved_consistent(int seed)
    {
        var random = new Random(seed);
        await PlayAsync("ABCDEFGH", 'A');
        for (var step = 0; step < 150; step++)
        {
            EntryId[] some = [.. Now.Entries.Where(_ => random.Next(4) == 0).Select(entry => entry.Id)];
            EntryId? any = Now.Entries.Count == 0 || random.Next(5) == 0 ? null : Now.Entries[random.Next(Now.Entries.Count)].Id;
            var tracks = Tracks(Titles[random.Next(8)] + Titles[random.Next(8)]);
            var before = Now;
            var kind = random.Next(18);
            await DoAsync(kind switch
            {
                0 => () => _nowPlaying.Remove(some),
                1 => () => _nowPlaying.Remove(some, inUpcoming: true),
                2 or 3 => () => _nowPlaying.Move(some, any),
                4 or 5 => () => _nowPlaying.Move(some, any, inUpcoming: true),
                6 => () => _nowPlaying.RemoveFromQueue(some),
                7 when random.Next(4) == 0 => _nowPlaying.Clear,
                8 when some.Length > 0 => () => _nowPlaying.ClearBefore(some[^1..]),
                9 => () => _nowPlaying.SetShuffle(!before.IsShuffled),
                10 => () => _nowPlaying.QueueNextAsync(tracks),
                11 => () => _nowPlaying.QueueLastAsync(tracks),
                12 => _nowPlaying.Next,
                13 => _nowPlaying.Previous,
                14 when any is { } chosen => random.Next(2) == 0 ? () => _nowPlaying.SetStopAfter(chosen) : () => _nowPlaying.PlayEntry(chosen),
                16 or 17 => () => _nowPlaying.ToggleSkip(some),
                15 => () => _nowPlaying.PlayNowAsync(Tracks("ABCDEFGH"), 3),
                _ => _nowPlaying.Undo,
            });

            var what = $"step {step}, {kind}";
            AssertConsistent(what);

            // Undo at once is exact, but for the queue marks of what comes back.
            if (kind is 0 or 1 or 2 or 3 or 4 or 5 or 10 or 11 && !ReferenceEquals(before.Entries, Now.Entries) && Now.LastChange is not null && random.Next(2) == 0)
            {
                var playing = Now.Playing?.Entry;
                await UndoAsync();
                AssertConsistent(what + ", undone");
                Assert.Same(before.Entries, Now.Entries);
                Assert.Null(Now.LastChange);
                if (Now.State == PlayerState.Playing) Assert.Same(playing, Now.Playing!.Entry);
                if (kind is not (0 or 1))
                {
                    Assert.Equal(before.Queued, Now.Queued);
                    Assert.Equal(before.Upcoming, Now.Upcoming);
                }
            }
        }

        if (PlayingIndex is null) await PlayAsync("ABCDEFGH", 'A'); // what played outside the list may be found in it again
        var (list, queued, skipped) = (List, Queued, Skipped);
        _nowPlaying.Dispose();
        _nowPlaying = Start(seed);
        await _nowPlaying.QueueLastAsync([]);
        Assert.Equal((list, queued, skipped), (List, Queued, Skipped));
        Assert.Null(Now.LastChange);
    }

    private void AssertConsistent(string what)
    {
        var ids = Now.Entries.Select(entry => entry.Id).ToHashSet();
        Assert.True(ids.Count == Now.Entries.Count, what);
        Assert.True(Now.Queued.All(entry => ids.Contains(entry.Id)), what);
        Assert.True(Now.Upcoming.All(entry => ids.Contains(entry.Id)), what);
        Assert.True(Now.Skipped.All(ids.Contains), what);
        Assert.True(!Now.Upcoming.Any(entry => Now.Skipped.Contains(entry.Id)), what);
        Assert.True(Now.Next is not { } next || !Now.Skipped.Contains(next.Id), what);
        Assert.True(Now.Upcoming.DistinctBy(entry => entry.Id).Count() == Now.Upcoming.Count, what);
        Assert.True(Now.Upcoming.Take(Now.Queued.Count).SequenceEqual(Now.Queued), what);
        Assert.True(Now.StopAfter is not { } target || ids.Contains(target) || target == Now.Playing?.Entry.Id, what);
        Assert.True(Now.State == PlayerState.Playing || Now.Playing is not { } playing || ids.Contains(playing.Entry.Id), what);
    }
}
