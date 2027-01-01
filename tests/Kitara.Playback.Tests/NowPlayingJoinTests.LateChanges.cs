using Kitara.Audio;
using Kitara.Audio.Tests;
using Kitara.Fields;
using Kitara.Library;

namespace Kitara.Playback.Tests;

// What the user changes while the next Entry is ready: it counts until the first sample of that one, which with a crossfade is where the overlap begins.
public sealed partial class NowPlayingJoinTests
{
    /// <summary>The length of each Track: within the lead, so the next is prepared at once, and such that each begins at another place in the tone's wave.</summary>
    private const double Length = 1 + (1 / 128.0);

    /// <summary>With a crossfade: as long as the period and the lead need, so the next is prepared at once.</summary>
    private const double CrossfadeLength = 3.5 + Period + (1 / 128.0);

    /// <summary>What of that is heard before a change: by then the next is ready also without a crossfade.</summary>
    private const double CrossfadeLeadIn = 1.2;

    /// <summary>Not a whole number of the tone's waves: the two that overlap would else sound like one that goes on.</summary>
    private const double Period = 1 + (1 / 128.0);

    private const double FadeIn = 0.25;

    private const string Pool = "ABCDEF";
    private const string Shuffled = "?";

    /// <summary>A change while A plays, with another Entry ready to follow it.</summary>
    /// <param name="Ready">The one that is ready before the change; <see cref="Shuffled"/> for one picked at random, null for none.</param>
    /// <param name="Next">The one that follows after it; null for none.</param>
    /// <param name="Later">The one that follows the <paramref name="Ready"/> one when the change comes just after that has started.</param>
    /// <param name="Crossfade">When it is about that: how each follows.</param>
    private sealed record Change(
        Action<NowPlayingJoinTests> Do, string? Ready, string? Next, string? Later, Action<NowPlayingJoinTests>? Before = null, string List = "ABCD", string Albums = "UVWXYZ", Ways? Crossfade = null)
    {
        public double Length => Crossfade is null ? NowPlayingJoinTests.Length : CrossfadeLength;
    }

    /// <summary>How the Entries of a <see cref="Change"/> overlap; null for not at all.</summary>
    /// <param name="Settings">In force before the change; also <paramref name="Ready"/>, how the ready one was to follow.</param>
    /// <param name="Next">How the next one follows after the change.</param>
    /// <param name="Later">How the one after the ready one follows, when the change comes just after that has started.</param>
    private sealed record Ways(CrossfadeSettings? Settings, Crossfade? Ready, Crossfade? Next, Crossfade? Later);

    private static readonly CrossfadeSettings On = new(TimeSpan.FromSeconds(Period), TimeSpan.FromSeconds(FadeIn), ExceptAlbums: false, WhenSkipping: false);
    private static readonly CrossfadeSettings ExceptAlbums = On with { ExceptAlbums = true };
    private static readonly CrossfadeSettings Shorter = On with { Period = TimeSpan.FromSeconds(Period / 2), FadeIn = TimeSpan.Zero };
    private static readonly Crossfade Overlap = new(On.Period, On.FadeIn);
    private static readonly Crossfade ShorterOverlap = new(Shorter.Period, Shorter.FadeIn);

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
        ["Crossfade on, with Tracks that are too short"] = new(test => test._nowPlaying.SetCrossfade(On), "B", "B", "C"),

        // These change how it follows.
        ["Crossfade on"] = new(test => test._nowPlaying.SetCrossfade(On), "B", "B", "C", Crossfade: new(null, null, Overlap, Overlap)),
        ["Crossfade off"] = new(test => test._nowPlaying.SetCrossfade(null), "B", "B", "C", Crossfade: new(On, Overlap, null, null)),
        ["Another period and fade-in"] = new(test => test._nowPlaying.SetCrossfade(Shorter), "B", "B", "C", Crossfade: new(On, Overlap, ShorterOverlap, ShorterOverlap)),
        ["Except albums"] = new(test => test._nowPlaying.SetCrossfade(ExceptAlbums), "B", "B", "C", Albums: "UUUUUU", Crossfade: new(On, Overlap, null, null)),
        ["Albums no exception any more"] = new(test => test._nowPlaying.SetCrossfade(On), "B", "B", "C", Albums: "UUUUUU", Crossfade: new(ExceptAlbums, null, Overlap, Overlap)),
        ["The playing Track is marked not to crossfade"] = new(test => test.Retag(FieldCode.DisableCrossfade, 1, "A"), "B", "B", "C", Crossfade: new(On, Overlap, null, Overlap)),
        ["What follows is marked not to crossfade"] = new(test => test.Retag(FieldCode.DisableCrossfade, 1, "B"), "B", "B", "C", Crossfade: new(On, Overlap, null, null)),
        ["What follows is no longer the next track of the album"] = new(test => test.Retag(FieldCode.TrackNo, 7, "B"), "B", "B", "C", Albums: "UUUUUU", Crossfade: new(ExceptAlbums, null, Overlap, Overlap)),

        // These change what follows, and with that maybe how.
        ["Queue Next, with a crossfade"] = new(test => test.QueueNext("E"), "B", "E", "E", Crossfade: new(On, Overlap, Overlap, Overlap)),
        ["Queue Next what is not the next track of the album"] = new(test => test.QueueNext("E"), "B", "E", "E", Albums: "UUUUUU", Crossfade: new(ExceptAlbums, null, Overlap, Overlap)),
        ["Remove what is not the next track of the album"] = new(test => test._nowPlaying.Remove(test.Ids("E")), "E", "B", "B", test => test.QueueNext("E"), Albums: "UUUUUU", Crossfade: new(ExceptAlbums, Overlap, null, Overlap)),
        ["Repeat one, with a crossfade"] = new(test => test._nowPlaying.SetRepeat(RepeatMode.One), "B", "A", "B", Crossfade: new(On, Overlap, Overlap, Overlap)),
        ["Stop after current, with a crossfade"] = new(test => test._nowPlaying.ToggleStopAfterCurrent(), "B", null, null, Crossfade: new(On, Overlap, null, null)),
        ["Stop after the one that plays, with a crossfade"] = new(test => test._nowPlaying.SetStopAfter(test.Ids("A")[0]), "B", null, "C", Crossfade: new(On, Overlap, null, Overlap)),
        ["Queue Last, with a crossfade"] = new(test => test.QueueLast("E"), "B", "B", "C", Crossfade: new(On, Overlap, Overlap, Overlap)),
    };

    public static TheoryData<string> AllChanges => [.. Changes.Keys];

    /// <summary>Those made while an Entry is ready.</summary>
    public static TheoryData<string> LateChanges => [.. Changes.Where(change => change.Value.Ready is not null).Select(change => change.Key)];

    /// <summary>Without the one that takes out what plays by then: that starts the next at once.</summary>
    public static TheoryData<string> TooLateChanges => [.. LateChanges.Select(row => row.Data).Except(["Remove what follows", "Remove what is not the next track of the album"])];

    /// <summary>Changes a <b>Field</b> of a Track, and has the Library say that something in it changed.</summary>
    private void Retag(FieldCode field, object value, string title)
    {
        SetField(field, value, title);
        EncodedMedia.Write(Path.Combine(_music, "new.flac"), "flac", "flac", Rate, Rate * 2, 0);
        _library.ScanAsync([_music], TestContext.Current.CancellationToken).Wait();
    }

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
        await AddToneAsync(Pool, change.Length, change.Albums);
        _nowPlaying.SetCrossfade(change.Crossfade?.Settings);
        await _nowPlaying.PlayNowAsync([.. change.List.Select(title => _tracks[title.ToString()])], 0);
        change.Before?.Invoke(this);
        if (change.Crossfade is not null)
        {
            HearUntil(CrossfadeLeadIn);
            // The player says where it is every 100 ms. To a Now Playing that hasn't heard of this place yet, it is too early for a next one that doesn't overlap.
            WaitUntil(() => _nowPlaying.Current.Position == _engine.Position, "Now Playing knows how far it is");
        }

        _nowPlaying.Settle(_player);
        var ready = Follows(change.Ready);
        WaitUntil(() => _watched.CanJoin == ready, $"{ready} is ready");
        return ready;
    }

    /// <summary>One of the <b>Tracks</b> that were heard: which, and how it overlapped the one before.</summary>
    private readonly record struct Played(string Title, Crossfade? Overlap);

    /// <summary>Where each starts, in frames, and after them where the last one ends.</summary>
    private static int[] Starts(IReadOnlyList<Played> played, double length)
    {
        var starts = new int[played.Count + 1];
        for (var i = 0; i < played.Count; i++)
        {
            if (i > 0) starts[i] -= Frames(played[i].Overlap?.Period);
            starts[i + 1] = starts[i] + (int)(length * Rate);
        }

        return starts;
    }

    private static int Frames(TimeSpan? time) => (int)((time?.TotalSeconds ?? 0) * Rate);

    /// <summary>
    /// What was heard is each of the Tracks from its first sample to its last, without a gap, and in an overlap with the
    /// gains of a crossfade: the old one falls on a straight line, the new one rises, and above 1 in sum both are divided by that.
    /// Of the last maybe only the start.
    /// </summary>
    private void AssertHeard(IReadOnlyList<Played> played, double length)
    {
        var frames = (int)(length * Rate);
        var starts = Starts(played, length);
        Assert.InRange(_heard.Count / 2, starts[^2] + 1, starts[^1]);
        var expected = new float[starts[^1] * 2];
        var tone = new float[frames * 2];
        for (var i = 0; i < played.Count; i++)
        {
            EncodedMedia.Tone(tone, (long)Pool.IndexOf(played[i].Title, StringComparison.Ordinal) * frames, frames, Rate);
            var overlap = played[i].Overlap;
            var (period, fadeIn) = (Frames(overlap?.Period), Math.Max(Frames(overlap?.FadeIn), Rate / 200));
            for (var frame = 0; frame < frames; frame++)
            {
                var at = starts[i] + frame;
                var (old, rising) = overlap is null ? (0, 1) : (Math.Max(0, 1 - ((double)frame / period)), Math.Min(1, (double)frame / fadeIn));
                var sum = Math.Max(1, old + rising);
                for (var sample = 0; sample < 2; sample++)
                {
                    ref var mixed = ref expected[(at * 2) + sample];
                    mixed = (float)(((mixed * old) + (tone[(frame * 2) + sample] * rising)) / sum);
                }
            }
        }

        AssertSame(expected, 0, $"it is not {string.Join(", then ", played)}");
    }

    /// <summary>Hears all of <paramref name="played"/> and, unless <paramref name="next"/> is null, the start of that one.</summary>
    private void HearAndCheck(double length, Played[] played, Played? next)
    {
        if (next is not { } last)
        {
            HearUntilStopped();
        }
        else
        {
            HearUntil((Starts([.. played, last], length)[^2] / (double)Rate) + (length / 2));
            WaitUntil(() => _player.Current.JoinCount == played.Length, $"{last.Title} has joined");
            _nowPlaying.Settle(_player);
            Assert.Equal(last.Title, TitleOf(_nowPlaying.Current.Playing!.Entry));
            // The output stays open, as nothing ended without another to follow.
            Assert.DoesNotContain(_playerRecorder.Seen, seen => seen.Snapshot.State == PlayerState.Stopped);
            played = [.. played, last];
        }

        AssertHeard(played, length);
        Assert.Equal(string.Concat(played.Skip(1).Select(one => one.Title)), string.Concat(_watched.Named));
    }

    private static Played? Following(string? title, Crossfade? overlap) => title is null ? null : new Played(title, overlap);

    private static readonly Played First = new("A", null);

    [Theory]
    [MemberData(nameof(AllChanges))]
    public async Task A_change_after_the_next_entry_was_prepared_decides_what_follows(string name)
    {
        var change = Changes[name];
        var ready = await PlayWithNextReadyAsync(change);
        HearUntil(change.Length / 2);
        var asked = _watched.Asked.Length;

        change.Do(this);
        _nowPlaying.Settle(_player);

        var next = Follows(change.Next);
        if (change.Next != change.Ready) Assert.NotEqual(ready, next);
        if (next is not null) WaitUntil(() => _watched.CanJoin == next, $"{next} is ready");
        Assert.Equal(next is null || next == ready ? [] : [next], _watched.Asked[asked..]); // what stays the next is not opened again
        HearAndCheck(change.Length, [First], Following(next, change.Crossfade?.Next));
    }

    [Theory]
    [MemberData(nameof(LateChanges))]
    public async Task A_change_as_the_playing_entry_ends_still_decides_what_follows(string name)
    {
        var change = Changes[name];
        var ready = await PlayWithNextReadyAsync(change);
        var asked = _watched.Asked.Length;

        _watched.AtHold = (null, () => HearToEnd(change.Length)); // all of A is over before the change is made
        change.Do(this);
        _nowPlaying.Settle(_player);

        var next = change.Next is null ? null : Follows(change.Next);
        HearAndCheck(change.Length, [First], Following(next, null)); // nothing is left to overlap
        // After what follows A only what follows that is opened.
        if (next == ready) Assert.InRange(_watched.Asked.Length - asked, 0, 1);
        else if (next is not null) Assert.Equal(next, _watched.Asked[asked]);
    }

    [Theory]
    [MemberData(nameof(TooLateChanges))]
    public async Task A_change_just_after_the_next_entry_started_decides_only_what_follows_that(string name)
    {
        var change = Changes[name];
        var ready = Following(await PlayWithNextReadyAsync(change), change.Crossfade?.Ready)!.Value;
        var started = Starts([First, ready], change.Length)[1] / (double)Rate;

        _watched.AtHold = (() => HearUntil(started + 0.01), null);
        change.Do(this);
        _nowPlaying.Settle(_player);

        Assert.Equal(ready.Title, TitleOf(_nowPlaying.Current.Playing!.Entry));
        var later = Following(Follows(change.Later), change.Crossfade?.Later);
        if (change.Crossfade is not null && later is { } last)
        {
            HearUntil(started + CrossfadeLeadIn); // while both are heard no third one can be
            WaitUntil(() => _watched.CanJoin == last.Title, $"{last.Title} is ready");
        }

        HearAndCheck(change.Length, [First, ready], later);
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
        HearAndCheck(Length, [First], new Played("E", null));
    }

    /// <summary>Hears the first Track to its end, until the engine knows that it is over.</summary>
    private void HearToEnd(double length = Length)
    {
        HearUntil(length);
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

        HearAndCheck(Length, [First], new Played("E", null));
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
