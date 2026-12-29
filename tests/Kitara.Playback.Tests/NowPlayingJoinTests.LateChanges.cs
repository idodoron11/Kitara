using Kitara.Audio.Tests;
using Kitara.Library;

namespace Kitara.Playback.Tests;

// What the user changes while the next Entry is ready: it counts until the first sample of that one.
public sealed partial class NowPlayingJoinTests
{
    /// <summary>The length of each Track: within the lead, so the next is prepared at once, and such that each begins at another place in the tone's wave.</summary>
    private const double Length = 1 + (1 / 128.0);

    private const string Pool = "ABCDEF";
    private const string Shuffled = "?";

    /// <summary>A change while A plays, with another Entry ready to follow it.</summary>
    /// <param name="Ready">The one that is ready before the change; <see cref="Shuffled"/> for one picked at random, null for none.</param>
    /// <param name="Next">The one that follows after it; null for none.</param>
    /// <param name="Later">The one that follows the <paramref name="Ready"/> one when the change comes just after that has started.</param>
    private sealed record Change(Action<NowPlayingJoinTests> Do, string? Ready, string? Next, string? Later, Action<NowPlayingJoinTests>? Before = null, string List = "ABCD", string Albums = "UVWXYZ");

    private static readonly Dictionary<string, Change> Changes = new()
    {
        // These change what follows.
        ["Queue Next"] = new(test => test.QueueNext("E"), "B", "E", "E"),
        ["Queue Last after the last, repeating all"] = new(test => test.QueueLast("E"), "A", "E", "E", test => test._nowPlaying.SetRepeat(RepeatMode.All), List: "A"),
        ["Queue Album Next"] = new(test => test._nowPlaying.QueueAlbumNextAsync(test._tracks["E"]), "B", "E", "E"),
        ["Move another to the front"] = new(test => test._nowPlaying.Move(test.Ids("C"), test.Ids("A")[0]), "B", "C", "D"),
        ["Move another to the front of what is upcoming"] = new(test => test._nowPlaying.Move(test.Ids("D"), null, inUpcoming: true), "B", "D", "D"),
        ["Remove what follows"] = new(test => test._nowPlaying.Remove(test.Ids("B")), "B", "C", "C"),
        ["Remove from queue, shuffled"] = new(test => test._nowPlaying.RemoveFromQueue(test.Ids("E")), "E", Shuffled, Shuffled, test => { test._nowPlaying.SetShuffle(true); test.QueueNext("E"); }),
        ["Clear"] = new(test => test._nowPlaying.Clear(), "B", null, null),
        ["Clear before a later one"] = new(test => test._nowPlaying.ClearBefore(test.Ids("C")), "B", "C", "C"),
        ["Undo Queue Next"] = new(test => test._nowPlaying.Undo(), "E", "B", "B", test => test.QueueNext("E")),
        ["Undo Remove"] = new(test => test._nowPlaying.Undo(), "C", "B", "D", test => test._nowPlaying.Remove(test.Ids("B"))),
        ["Undo Move"] = new(test => test._nowPlaying.Undo(), "D", "B", null, test => test._nowPlaying.Move(test.Ids("D"), test.Ids("A")[0])),
        ["Select another"] = new(test => test._nowPlaying.FollowCursor(test._tracks["D"]), "B", "D", "D"),
        ["Select one that is not in the list"] = new(test => test._nowPlaying.FollowCursor(test._tracks["E"]), "B", "E", "E"),
        ["Select nothing any more"] = new(test => test._nowPlaying.FollowCursor(null), "C", "B", "D", test => test._nowPlaying.FollowCursor(test._tracks["C"])),
        ["Shuffle on"] = new(test => test._nowPlaying.SetShuffle(true), "B", Shuffled, Shuffled),
        ["Shuffle off"] = new(test => test._nowPlaying.SetShuffle(false), Shuffled, "B", null /* the seed picks D, the last */, test => test._nowPlaying.SetShuffle(true)),
        ["Shuffle by album"] = new(test => test._nowPlaying.SetShuffleSettings(new ShuffleSettings(ShuffleBy.Album)), Shuffled, "C", Shuffled, test => test._nowPlaying.SetShuffle(true), Albums: "UVUXYZ"),
        ["Repeat one"] = new(test => test._nowPlaying.SetRepeat(RepeatMode.One), "B", "A", "B"),
        ["Repeat one no more"] = new(test => test._nowPlaying.SetRepeat(RepeatMode.Off), "A", "B", "B", test => test._nowPlaying.SetRepeat(RepeatMode.One)),
        ["Repeat all no more, at the last"] = new(test => test._nowPlaying.SetRepeat(RepeatMode.Off), "A", null, null, test => test._nowPlaying.SetRepeat(RepeatMode.All), List: "A"),
        ["Skip what follows"] = new(test => test._nowPlaying.ToggleSkip(test.Ids("B")), "B", "C", "C"),
        ["Skip an earlier one no more"] = new(test => test._nowPlaying.ToggleSkip(test.Ids("B")), "C", "B", "D", test => test._nowPlaying.ToggleSkip(test.Ids("B"))),
        ["Stop after current"] = new(test => test._nowPlaying.ToggleStopAfterCurrent(), "B", null, null),
        ["Stop after the one that plays"] = new(test => test._nowPlaying.SetStopAfter(test.Ids("A")[0]), "B", null, "C"),

        // Nothing was to follow before these.
        ["Queue Last after the last"] = new(test => test.QueueLast("E"), null, "E", null, List: "A"),
        ["Stop after current no more"] = new(test => test._nowPlaying.ToggleStopAfterCurrent(), null, "B", null, test => test._nowPlaying.ToggleStopAfterCurrent()),
        ["Undo Clear"] = new(test => test._nowPlaying.Undo(), null, "B", null, test => test._nowPlaying.Clear()),

        // These do not change it.
        ["Queue Next behind another"] = new(test => test.QueueNext("F"), "E", "E", "F", test => test.QueueNext("E")),
        ["Queue Last"] = new(test => test.QueueLast("E"), "B", "B", "C"),
        ["Queue Album Next behind the playing album"] = new(test => test._nowPlaying.QueueAlbumNextAsync(test._tracks["E"]), "B", "B", "E", Albums: "UUWXYZ"),
        ["Move behind what follows"] = new(test => test._nowPlaying.Move(test.Ids("D"), test.Ids("B")[0]), "B", "B", "D"),
        ["Move behind what follows in what is upcoming"] = new(test => test._nowPlaying.Move(test.Ids("D"), test.Ids("B")[0], inUpcoming: true), "B", "B", "D"),
        ["Remove a later one"] = new(test => test._nowPlaying.Remove(test.Ids("C")), "B", "B", "D"),
        ["Remove from queue"] = new(test => test._nowPlaying.RemoveFromQueue(test.Ids("E")), "E", "E", "B", test => test.QueueNext("E")),
        ["Clear, repeating one"] = new(test => test._nowPlaying.Clear(), "A", "A", "A", test => test._nowPlaying.SetRepeat(RepeatMode.One)),
        ["Clear before what follows"] = new(test => test._nowPlaying.ClearBefore(test.Ids("B")), "B", "B", "C"),
        ["Undo Queue Last"] = new(test => test._nowPlaying.Undo(), "B", "B", "C", test => test.QueueLast("E")),
        ["Select what follows"] = new(test => test._nowPlaying.FollowCursor(test._tracks["B"]), "B", "B", "C"),
        ["Shuffle with one left"] = new(test => test._nowPlaying.SetShuffle(true), "B", "B", "A", List: "AB"),
        ["Shuffle settings while it is off"] = new(test => test._nowPlaying.SetShuffleSettings(new ShuffleSettings(ShuffleBy.Album)), "B", "B", "C"),
        ["Repeat all"] = new(test => test._nowPlaying.SetRepeat(RepeatMode.All), "B", "B", "C"),
        ["Skip a later one"] = new(test => test._nowPlaying.ToggleSkip(test.Ids("C")), "B", "B", "D"),
        ["Stop after what follows"] = new(test => test._nowPlaying.SetStopAfter(test.Ids("B")[0]), "B", "B", null),
        ["Stop after a later one"] = new(test => test._nowPlaying.SetStopAfter(test.Ids("C")[0]), "B", "B", "C"),
    };

    public static TheoryData<string> AllChanges => [.. Changes.Keys];

    /// <summary>Those made while an Entry is ready.</summary>
    public static TheoryData<string> LateChanges => [.. Changes.Where(change => change.Value.Ready is not null).Select(change => change.Key)];

    /// <summary>Without the one that takes out what plays by then: that starts the next at once.</summary>
    public static TheoryData<string> TooLateChanges => [.. LateChanges.Select(row => row.Data).Except(["Remove what follows"])];

    private EntryId[] Ids(string titles) => [.. titles.Select(title => _nowPlaying.Current.Entries.First(entry => TitleOf(entry) == title.ToString()).Id)];

    private void QueueNext(string title) => _nowPlaying.QueueNextAsync([_tracks[title]]).Wait();

    private void QueueLast(string title) => _nowPlaying.QueueLastAsync([_tracks[title]]).Wait();

    private static string? TitleOf(Entry? entry) => entry is null ? null : Path.GetFileNameWithoutExtension(entry.Path);

    /// <summary>What the list says follows the playing Entry; it has to be <paramref name="expected"/>, unless that was picked at random.</summary>
    private string? Follows(string? expected)
    {
        var follows = TitleOf(_nowPlaying.Current.Next);
        if (expected == Shuffled) Assert.NotNull(follows);
        else Assert.Equal(expected, follows);
        return follows;
    }

    /// <summary>Plays A with another Entry ready to follow it.</summary>
    /// <returns>Which.</returns>
    private async Task<string?> PlayWithNextReadyAsync(Change change)
    {
        await AddToneAsync(Pool, Length, change.Albums);
        await _nowPlaying.PlayNowAsync([.. change.List.Select(title => _tracks[title.ToString()])], 0);
        change.Before?.Invoke(this);
        _nowPlaying.Settle(_player);
        var ready = Follows(change.Ready);
        WaitUntil(() => _watched.CanJoin == ready, $"{ready} is ready");
        return ready;
    }

    /// <summary>What was heard is each of the <b>Tracks</b> from its first sample to its last, without a gap; of the last maybe only the start.</summary>
    private void AssertHeard(string titles)
    {
        var frames = (int)(Length * Rate);
        var tone = new float[frames * 2];
        Assert.InRange(_heard.Count / 2, ((titles.Length - 1) * frames) + 1, titles.Length * frames);
        for (var i = 0; i < titles.Length; i++)
        {
            EncodedMedia.Tone(tone, (long)Pool.IndexOf(titles[i]) * frames, frames, Rate);
            AssertSame(tone, i * frames, $"it is not {titles[i]}");
        }
    }

    /// <summary>Hears <paramref name="played"/> to its end and, unless <paramref name="next"/> is null, the start of that one.</summary>
    private void HearAndCheck(string played, string? next)
    {
        if (next is null)
        {
            HearUntilStopped();
        }
        else
        {
            HearUntil((played.Length + 0.5) * Length);
            WaitUntil(() => _player.Current.JoinCount == played.Length, $"{next} has joined");
            _nowPlaying.Settle(_player);
            Assert.Equal(next, TitleOf(_nowPlaying.Current.Playing!.Entry));
            // The output stays open, as nothing ended without another to follow.
            Assert.DoesNotContain(_playerRecorder.Seen, seen => seen.Snapshot.State == PlayerState.Stopped);
        }

        AssertHeard(played + next);
        Assert.Equal((played + next)[1..], string.Concat(_watched.Named));
    }

    [Theory]
    [MemberData(nameof(AllChanges))]
    public async Task A_change_after_the_next_entry_was_prepared_decides_what_follows(string name)
    {
        var change = Changes[name];
        var ready = await PlayWithNextReadyAsync(change);
        HearUntil(Length / 2);
        var asked = _watched.Asked.Length;

        change.Do(this);
        _nowPlaying.Settle(_player);

        var next = Follows(change.Next);
        if (change.Next != change.Ready) Assert.NotEqual(ready, next);
        Assert.Equal(next is null || next == ready ? [] : [next], _watched.Asked[asked..]); // what stays the next is not opened again
        HearAndCheck("A", next);
    }

    [Theory]
    [MemberData(nameof(LateChanges))]
    public async Task A_change_as_the_playing_entry_ends_still_decides_what_follows(string name)
    {
        var change = Changes[name];
        var ready = await PlayWithNextReadyAsync(change);
        var asked = _watched.Asked.Length;

        _watched.AtHold = (null, HearToEnd); // all of A is over before the change is made
        change.Do(this);
        _nowPlaying.Settle(_player);

        var next = change.Next is null ? null : Follows(change.Next);
        HearAndCheck("A", next);
        // After what follows A only what follows that is opened.
        if (next == ready) Assert.InRange(_watched.Asked.Length - asked, 0, 1);
        else if (next is not null) Assert.Equal(next, _watched.Asked[asked]);
    }

    [Theory]
    [MemberData(nameof(TooLateChanges))]
    public async Task A_change_just_after_the_next_entry_started_decides_only_what_follows_that(string name)
    {
        var change = Changes[name];
        var ready = (await PlayWithNextReadyAsync(change))!;

        _watched.AtHold = (() => HearUntil(Length + 0.01), null);
        change.Do(this);
        _nowPlaying.Settle(_player);

        Assert.Equal(ready, TitleOf(_nowPlaying.Current.Playing!.Entry));
        HearAndCheck("A" + ready, Follows(change.Later));
    }

    [Fact]
    public async Task Removing_the_entry_that_has_just_started_starts_the_one_after_it()
    {
        await PlayWithNextReadyAsync(Changes["Remove what follows"]);

        _watched.AtHold = (() => HearUntil(Length + 0.01), null);
        _nowPlaying.Remove(Ids("B"));
        _nowPlaying.Settle(_player);

        Assert.Equal("C", TitleOf(_nowPlaying.Current.Playing!.Entry));
        Assert.Equal("ACD", string.Concat(_nowPlaying.Current.Entries.Select(TitleOf)));
    }

    [Fact]
    public async Task A_change_that_waits_for_another_command_as_the_playing_entry_ends_counts_too()
    {
        await PlayWithNextReadyAsync(Changes["Queue Next"]);
        void AskAsItEnds(object? sender, NowPlayingSnapshot snapshot)
        {
            _nowPlaying.Changed -= AskAsItEnds;
            _nowPlaying.QueueNextAsync([_tracks["E"]]);
            HearToEnd();
            _watched.AtHold = (HearSomeMore, null); // just before the second command
        }

        _nowPlaying.Changed += AskAsItEnds;
        QueueLast("F");

        _nowPlaying.Settle(_player);
        HearAndCheck("A", "E");
    }

    /// <summary>Hears the first Track to its end, until the engine knows that it is over.</summary>
    private void HearToEnd()
    {
        HearUntil(Length);
        WaitUntil(() => _engine.HasEnded, "it is over");
    }

    /// <summary>Takes what is there, if anything, as a device does.</summary>
    private void HearSomeMore()
    {
        var buffer = new float[480 * 2];
        _heard.AddRange(buffer.AsSpan(0, _capture.Drain(buffer) * 2));
    }

    [Fact]
    public async Task A_change_counts_though_the_playing_entry_ends_while_the_library_is_read_for_it()
    {
        await PlayWithNextReadyAsync(Changes["Queue Next"]);

        await _nowPlaying.QueueNextAsync(new WatchedTracks([_tracks["E"]], whenRead: () =>
        {
            HearToEnd();
            HearSomeMore();
        }));
        _nowPlaying.Settle(_player);

        HearAndCheck("A", "E");
    }

    /// <summary>Tracks that say when they are looked up.</summary>
    private sealed class WatchedTracks(TrackId[] tracks, Action whenRead) : IReadOnlyList<TrackId>
    {
        private Action? _whenRead = whenRead;

        public int Count => Read().Length;

        public TrackId this[int index] => Read()[index];

        public IEnumerator<TrackId> GetEnumerator() => Read().AsEnumerable().GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

        private TrackId[] Read()
        {
            Interlocked.Exchange(ref _whenRead, null)?.Invoke();
            return tracks;
        }
    }
}
