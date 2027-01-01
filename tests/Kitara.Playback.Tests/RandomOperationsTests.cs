using Kitara.Audio;
using Kitara.Fields;
using Kitara.Library;
using Kitara.Tags.Tests;
using Microsoft.Extensions.Logging;

namespace Kitara.Playback.Tests;

/// <summary>
/// What always holds, whatever the user does in whatever order: many random operations from seeded
/// numbers, over a scripted player and a real <b>Library</b> in a temporary folder.
/// </summary>
public sealed class RandomOperationsTests : LibraryTestBase
{
    private const string Titles = "ABCDEFGHIJKL";

    /// <summary>How many seeds run; KITARA_RANDOM_SEEDS asks for more than the usual few.</summary>
    private static readonly int SeedCount = int.TryParse(Environment.GetEnvironmentVariable("KITARA_RANDOM_SEEDS"), out var count) ? count : 20;

    private const int Steps = 250;

    private readonly HashSet<char> _lost = [];
    private readonly ErrorLog _log = new();
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _wrongStarts = [];
    private const string Marked = "CH"; // not to crossfade
    private static readonly TimeSpan PlayLength = TimeSpan.FromSeconds(100); // of every file in the scripted player

    private volatile CrossfadeSettings?[] _crossfades = [null]; // what may be in force: two while that changes
    private ScriptedPlayer _player = new();
    private NowPlaying _nowPlaying;

    public RandomOperationsTests()
    {
        for (var i = 0; i < Titles.Length; i++)
        {
            TaggedMedia.Mp3(_music, Titles[i] + ".mp3", new TestTags(Title: Titles[i].ToString(), Artist: $"Artist {i % 4}", Album: $"Album {i / 3}", TrackNo: (uint)i + 1));
        }

        ScanAsync().GetAwaiter().GetResult();
        SetField(FieldCode.FileDuration, PlayLength.Ticks, _tracks.Keys);
        SetField(FieldCode.DisableCrossfade, 1, Marked.Select(title => title.ToString()));
        _nowPlaying = Start(0);
    }

    public override void Dispose()
    {
        _nowPlaying.Dispose();
        base.Dispose();
    }

    /// <summary>With two that found rare failures of Undo: with the playing Entry outside the list and the one before it queued, and in the second round of a random order.</summary>
    public static TheoryData<int> Seeds => [.. Enumerable.Range(1, SeedCount).Concat([963, 2149])];

    private NowPlaying Start(int seed)
    {
        _player = new ScriptedPlayer();
        _player.Joining += CheckIsTheNamed;
        _player.Joining += CheckOverlap;
        _player.Replacing += CheckOverlapOfSkip;
        _crossfades = [null];
        return new NowPlaying(_player, _library, _log, new Random(seed));
    }

    /// <summary>What starts by itself overlaps as the settings say, unless one of the two is marked not to.</summary>
    private void CheckOverlap(string path, Crossfade? crossfade)
    {
        var isMarked = new[] { _player.Current.Path, path }.Any(either => Marked.Contains(Path.GetFileNameWithoutExtension(either)!, StringComparison.Ordinal));
        if (_crossfades.All(settings => crossfade != (settings is null || isMarked ? null : new Crossfade(settings.Period, settings.FadeIn))))
        {
            _wrongStarts.Enqueue($"{path} started with {crossfade?.ToString() ?? "no crossfade"}, marked: {isMarked}; ");
        }
    }

    /// <summary>What the user starts overlaps what plays as the settings say, unless one of the two is marked not to, or they are the same.</summary>
    private void CheckOverlapOfSkip(string path, Crossfade? crossfade)
    {
        var playing = _player.Current.Path;
        var mayNot = playing == path || new[] { playing, path }.Any(either => Marked.Contains(Path.GetFileNameWithoutExtension(either)!, StringComparison.Ordinal));
        if (_crossfades.All(settings => crossfade != (settings is not { WhenSkipping: true } || mayNot ? null : new Crossfade(settings.Period, settings.FadeIn))))
        {
            _wrongStarts.Enqueue($"{path} was started beside {playing} with {crossfade?.ToString() ?? "no crossfade"}; ");
        }
    }

    /// <summary>What is heard by itself is what the last snapshot named, unless that one cannot play.</summary>
    private void CheckIsTheNamed(string path, Crossfade? crossfade)
    {
        var named = Now.Next?.Path;
        if (named is null || (named != path && File.Exists(named))) _wrongStarts.Enqueue($"{path} started, but {named ?? "nothing"} was named; ");
    }

    private NowPlayingSnapshot Now => _nowPlaying.Current;

    private TrackId[] Tracks(string titles) => [.. titles.Select(title => _tracks[title.ToString()])];

    private static string Titled(IEnumerable<Entry> entries) => string.Concat(entries.Select(entry => Path.GetFileNameWithoutExtension(entry.Path)));

    /// <summary>Runs <paramref name="action"/> and waits until what it led to has run.</summary>
    private async Task DoAsync(Action action)
    {
        action();
        await SettleAsync();
        // The playing Entry can have ended only in there, and what follows it started after.
        _player.EndNoMore();
        await SettleAsync();
    }

    private async Task SettleAsync()
    {
        await _nowPlaying.QueueLastAsync([]); // the command
        await _nowPlaying.QueueLastAsync([]); // what the player raised meanwhile
        Assert.True(SpinWait.SpinUntil(() => !_player.IsNextHeld, TimeSpan.FromSeconds(10)), "the next Entry is held for good");
    }

    /// <summary>With one that found a rare failure: a Queued entry that started after a removal stayed queued.</summary>
    public static TheoryData<int> LateSeeds => [.. Enumerable.Range(1, SeedCount), 376];

    [Theory]
    [MemberData(nameof(Seeds))]
    public Task What_is_announced_as_next_starts_and_the_upcoming_entries_and_the_playing_one_stay_consistent(int seed) => RunAsync(seed, endsDuringCommands: false);

    [Theory]
    [MemberData(nameof(LateSeeds))]
    public Task The_same_holds_when_the_playing_entry_ends_as_a_command_runs(int seed) => RunAsync(seed, endsDuringCommands: true);

    /// <summary>Those are the states in which an Entry that played can be queued again and be the last before the playing one.</summary>
    [Theory]
    [MemberData(nameof(LateSeeds))]
    public Task The_same_holds_when_the_playing_entry_is_removed_while_stopped_in_random_order(int seed) => RunAsync(seed, endsDuringCommands: false, stops: true);

    private async Task RunAsync(int seed, bool endsDuringCommands, bool stops = false)
    {
        var random = new Random(seed);
        var crossfadeRandom = new Random(~seed); // its own, so the other operations of a seed stay the same
        _nowPlaying.Dispose();
        _nowPlaying = Start(seed);
        await _nowPlaying.PlayNowAsync(Tracks(stops ? "ABC" : Titles), 0); // few: an order soon follows another
        if (stops)
        {
            _nowPlaying.SetShuffle(true);
            _nowPlaying.SetRepeat(RepeatMode.All);
            await SettleAsync();
        }

        var done = new List<string>();

        for (var step = 0; step < Steps; step++)
        {
            var before = Now;
            var (name, action) = stops && random.Next(3) == 0 ? PickStop(random, before) : Pick(random, before, seed);
            // Half the commands come just as the playing Entry ends, with the next one ready: before that is held, or after.
            // Not a file that comes back: it was passed over when the next one was prepared.
            var ends = endsDuringCommands && name is not ("End" or "Lose or bring back") ? random.Next(4) : 0;
            if (ends is 1 or 2)
            {
                await DoAsync(() => _nowPlaying.Seek(TimeSpan.FromSeconds(50)));
                await DoAsync(() => _nowPlaying.Seek(TimeSpan.FromSeconds(98)));
                _player.EndAtHold(after: ends == 2);
            }

            var crossfade = "";
            if (crossfadeRandom.Next(5) == 0)
            {
                // Together with the operation, and before or after it, so also as the playing Entry ends.
                var (settings, change) = PickCrossfade(crossfadeRandom);
                var (first, second) = crossfadeRandom.Next(2) == 0 ? (change, action) : (action, change);
                action = () => { first(); second(); };
                crossfade = settings is null ? " with crossfade off" : $" with crossfade {settings.Period.TotalSeconds} s";
            }

            done.Add(name + crossfade + ends switch { 1 => " just after the end", 2 => " at the end", _ => "" });
            var what = $"seed {seed}, step {step}: {string.Join(", ", done.TakeLast(6))}; before it {Picture(before)}, after it ";

            await DoAsync(action);
            _crossfades = [_crossfades[^1]];

            var now = Now;
            what += $"{Picture(now)}, player {_player.Current}; ";
            Assert.True(_log.Errors.IsEmpty, what + string.Concat(_log.Errors));
            Assert.True(_wrongStarts.IsEmpty, what + string.Concat(_wrongStarts));
            if (name == "Play") CheckQueueAfterPlay(before, now, what);
            if (name == "End" && before.State == PlayerState.Playing) CheckWhatFollowed(before, now, what);
            if (now.State == PlayerState.Playing) Assert.True(now.Playing!.Entry.Path == _player.Current.Path && _player.Current.State == PlayerState.Playing, what);

            var ids = now.Entries.Select(entry => entry.Id).ToHashSet();
            Assert.True(now.Upcoming.All(entry => ids.Remove(entry.Id)), what); // in the list, and once
            Assert.True(now.Playing is not { } playing || now.Upcoming.All(entry => entry.Id != playing.Entry.Id), what);
            Assert.True(now.Queued.SequenceEqual(now.Upcoming.Take(now.Queued.Count)), what);
        }
    }

    private void CheckWhatFollowed(NowPlayingSnapshot before, NowPlayingSnapshot now, string what)
    {
        if (before.Next is null) Assert.True(!now.IsPlayingOrPaused, what);
        else if (File.Exists(before.Next.Path)) Assert.True(now.State == PlayerState.Playing && now.Playing!.Entry.Id == before.Next.Id, what);
    }

    /// <summary>Play uses up only what starts, unless something queued cannot play.</summary>
    private static void CheckQueueAfterPlay(NowPlayingSnapshot before, NowPlayingSnapshot now, string what)
    {
        if (before.State != PlayerState.Stopped || !before.Queued.All(entry => File.Exists(entry.Path))) return;
        Assert.True(before.Queued.Where(entry => entry.Id != now.Playing?.Entry.Id).SequenceEqual(now.Queued), what);
    }

    private (CrossfadeSettings? Settings, Action Change) PickCrossfade(Random random)
    {
        var settings = random.Next(4) == 0 ? null : new CrossfadeSettings(TimeSpan.FromSeconds(random.Next(1, 31)), TimeSpan.FromSeconds(random.Next(11)), random.Next(2) == 0, WhenSkipping: random.Next(3) > 0);
        return (settings, () =>
        {
            _crossfades = [.. _crossfades, settings]; // here, as a restart just before it begins without one
            _nowPlaying.SetCrossfade(settings);
        });
    }

    private (string Name, Action Action) PickStop(Random random, NowPlayingSnapshot now) => random.Next(3) switch
    {
        0 when now.IsPlayingOrPaused => ("Stop", _nowPlaying.Stop),
        1 when now.Playing is { } playing => ("Remove the playing one", () => _nowPlaying.Remove([playing.Entry.Id])),
        2 => ("Previous", _nowPlaying.Previous),
        _ => ("Play", _nowPlaying.Play),
    };

    private (string Name, Action Action) Pick(Random random, NowPlayingSnapshot now, int seed)
    {
        EntryId[] some = [.. now.Entries.Where(_ => random.Next(5) == 0).Select(entry => entry.Id)];
        EntryId? any = now.Entries.Count == 0 ? null : now.Entries[random.Next(now.Entries.Count)].Id;
        var tracks = Tracks($"{Titles[random.Next(Titles.Length)]}{Titles[random.Next(Titles.Length)]}");
        return random.Next(34) switch
        {
            0 => ("Remove", () => _nowPlaying.Remove(some)),
            1 => ("Move", () => _nowPlaying.Move(some, any)),
            2 => ("Move in upcoming", () => _nowPlaying.Move(some, any, inUpcoming: true)),
            3 => ("Remove from queue", () => _nowPlaying.RemoveFromQueue(some)),
            4 when random.Next(4) == 0 => ("Clear", _nowPlaying.Clear),
            5 when some.Length > 0 && random.Next(3) == 0 => ("Clear before", () => _nowPlaying.ClearBefore(some[^1..])),
            6 => ("Shuffle", () => _nowPlaying.SetShuffle(!now.IsShuffled)),
            7 or 8 => ("Queue next", () => _nowPlaying.QueueNextAsync(tracks)),
            9 => ("Queue last", () => _nowPlaying.QueueLastAsync(tracks)),
            10 => ("Next", _nowPlaying.Next),
            11 or 12 => ("Previous", _nowPlaying.Previous),
            13 when any is not null => ("Stop after", () => _nowPlaying.SetStopAfter(any)),
            14 when any is { } chosen => ("Play entry", () => _nowPlaying.PlayEntry(chosen)),
            15 => ("Skip", () => _nowPlaying.ToggleSkip(some)),
            16 when random.Next(3) == 0 => ("Play now", () => _nowPlaying.PlayNowAsync(Tracks(Titles), random.Next(Titles.Length))),
            17 => ("Undo", _nowPlaying.Undo),
            18 => ("Repeat", () => _nowPlaying.SetRepeat((RepeatMode)random.Next(3))),
            19 => ("Next album", _nowPlaying.NextAlbum),
            20 => ("Previous album", _nowPlaying.PreviousAlbum),
            21 => ("Keep played", () => _nowPlaying.SetKeepPlayed(random.Next(5))),
            22 => ("Shuffle settings", () => _nowPlaying.SetShuffleSettings(
                new ShuffleSettings((ShuffleBy)random.Next(2), random.Next(2) == 0, (ShuffleMode)random.Next(4), (random.NextDouble() * 2) - 1))),
            23 => ("Follow cursor", () => _nowPlaying.FollowCursor(random.Next(3) == 0 ? null : tracks[0])),
            24 => ("Queue album next", () => _nowPlaying.QueueAlbumNextAsync(tracks[0])),
            25 => ("Queue next and play", () => _nowPlaying.QueueNextAndPlayAsync(tracks)),
            26 => ("Play or pause", _nowPlaying.TogglePlayPause),
            27 => ("Seek", () => _nowPlaying.Seek(TimeSpan.FromSeconds(now.Position.TotalSeconds == 50 ? 98 : 50))), // or where the next one is prepared
            28 => ("Break", BreakPlaying),
            29 => ("Lose or bring back", () => LoseOrBringBack(Titles[random.Next(Titles.Length)])),
            30 when random.Next(3) == 0 => ("Restart", () => Restart(seed)),
            _ => ("End", _player.End),
        };
    }

    private void BreakPlaying()
    {
        if (_player.Current.State == PlayerState.Playing) _player.Break();
    }

    private void LoseOrBringBack(char title)
    {
        var path = Mp3(title.ToString());
        if (_lost.Remove(title)) File.Move(path + ".gone", path);
        else if (_lost.Add(title)) File.Move(path, path + ".gone");
    }

    /// <summary>Starts Now Playing over; the list comes back. Repeat and shuffle are off then.</summary>
    private void Restart(int seed)
    {
        _nowPlaying.Dispose();
        var before = Now;
        _nowPlaying = Start(seed);
        _nowPlaying.QueueLastAsync([]).GetAwaiter().GetResult();
        Assert.Equal(Titled(before.Entries), Titled(Now.Entries));
        Assert.Equal(before.Skipped.Count, Now.Skipped.Count);

        // Without the playing Entry in the list, another of the same file, also a queued one, is the playing one now.
        if (before.Playing is { } playing && before.Entries.Contains(playing.Entry)) Assert.Equal(Titled(before.Queued), Titled(Now.Queued));
    }

    private static string Picture(NowPlayingSnapshot now) =>
        $"[{now.State} {(now.Playing is { } playing ? Titled([playing.Entry]) : "nothing")} of {Titled(now.Entries)}, queued {Titled(now.Queued)}, "
        + $"upcoming {Titled(now.Upcoming)}, repeat {now.Repeat}{(now.IsShuffled ? ", shuffled" : "")}]";

    /// <summary>Keeps what a command threw: Now Playing logs that and goes on.</summary>
    private sealed class ErrorLog : ILogger<NowPlaying>
    {
        public System.Collections.Concurrent.ConcurrentQueue<Exception> Errors { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (exception is not null) Errors.Enqueue(exception);
        }
    }
}
