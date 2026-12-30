using Kitara.Audio;
using Kitara.Audio.Tests;
using Kitara.Fields;
using Kitara.Library;
using Kitara.Settings.Tests;
using Kitara.Tags.Tests;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Playback.Tests;

/// <summary>
/// How the <b>Entry</b> that plays next follows the playing one without a gap: one long tone is cut into
/// <b>Tracks</b>, and what is heard has to be that tone again.
/// </summary>
public sealed partial class NowPlayingJoinTests : LibraryTestBase
{
    private const int Rate = 48000;

    private readonly CaptureAudioOutput _capture = new();
    private readonly AudioEngine _engine;
    private readonly WatchedEngine _watched;
    private readonly FakeTime _time = new();
    private readonly Player _player;
    private readonly NowPlaying _nowPlaying;
    private readonly NowPlayingRecorder _recorder;
    private readonly SnapshotRecorder _playerRecorder;
    private readonly List<float> _heard = [];

    public NowPlayingJoinTests()
    {
        _engine = new AudioEngine(_capture, NullLogger<AudioEngine>.Instance);
        _watched = new WatchedEngine(_engine);
        _player = new Player(_watched, NullLogger<Player>.Instance, _time);
        _nowPlaying = new NowPlaying(_player, _library, NullLogger<NowPlaying>.Instance, new Random(2));
        _recorder = new NowPlayingRecorder(_nowPlaying);
        _playerRecorder = new SnapshotRecorder(_player);
        _watched.NamedNow = () => TitleOf(_nowPlaying.Current.Next);
    }

    public override void Dispose()
    {
        _recorder.Dispose();
        _playerRecorder.Dispose();
        _nowPlaying.Dispose();
        _time.Run(); // closing waits for a cut that nobody takes
        _player.Dispose();
        _engine.Dispose();
        _capture.Dispose();
        base.Dispose();
    }

    /// <summary>Says which files were prepared to follow, and which of them can start by themselves.</summary>
    private sealed class WatchedEngine(IAudioEngine inner) : ForwardingEngine(inner)
    {
        private readonly List<string> _asked = [];
        private bool _joins;
        private volatile bool _isHeld;

        public string[] Asked
        {
            get { lock (_asked) return [.. _asked]; }
        }

        /// <summary>How many files have been prepared, and let start by themselves, so far.</summary>
        public int Ready { get; private set; }

        /// <summary>The file that can start by itself, unless it is held at the moment.</summary>
        public string? CanJoin => _joins && !_isHeld ? Asked[^1] : null;

        public override void DropPrepared()
        {
            base.DropPrepared();
            _joins = false;
        }

        /// <summary>Which Entry Now Playing names as the next.</summary>
        public Func<string?> NamedNow { get; set; } = () => null;

        /// <summary>The one it named at each start of a prepared file, before it could hear of that.</summary>
        public List<string?> Named { get; } = [];

        public override AudioFileInfo? FollowJoin()
        {
            Named.Add(NamedNow());
            return base.FollowJoin();
        }

        /// <summary>Runs once, just before or just after the next time that the join is held.</summary>
        public (Action? Before, Action? After) AtHold { get; set; }

        public override bool HoldJoin()
        {
            var (before, after) = AtHold;
            AtHold = default;
            before?.Invoke();
            var held = _isHeld = base.HoldJoin();
            after?.Invoke();
            return held;
        }

        /// <summary>Runs before a file that was asked for is opened while another plays, on the player's thread, and may hold that up.</summary>
        public Action<string>? Opening { get; set; }

        public override AudioOpenResult Prepare(string path, IFileEqualiser? equaliser)
        {
            Opening?.Invoke(Path.GetFileNameWithoutExtension(path));
            return base.Prepare(path, equaliser);
        }

        public override Task<AudioOpenResult> PrepareNextAsync(string path, IFileEqualiser? equaliser)
        {
            lock (_asked) _asked.Add(Path.GetFileNameWithoutExtension(path));
            _joins = false;
            return base.PrepareNextAsync(path, equaliser);
        }

        public override void JoinPrepared(Crossfade? crossfade)
        {
            base.JoinPrepared(crossfade);
            _isHeld = false;
            if (_joins) return;
            _joins = true;
            Ready++;
        }
    }

    /// <summary>Adds Tracks to the Library that hold one tone, one after the other.</summary>
    /// <param name="albums">The album of each, one letter for it; null for none. They are numbered from 1 in the order of <paramref name="titles"/>.</param>
    private async Task<TrackId[]> AddToneAsync(string titles, double seconds, string? albums = null)
    {
        var frames = (int)(seconds * Rate);
        for (var i = 0; i < titles.Length; i++)
        {
            var path = EncodedMedia.Write(Path.Combine(_music, titles[i] + ".flac"), "flac", "flac", Rate, frames, 0, first: (long)i * frames);
            TaggedMedia.Edit(path, file =>
            {
                file.Tag.Title = titles[i].ToString();
                file.Tag.Performers = ["Artist"];
                file.Tag.Album = albums?[i].ToString();
                file.Tag.Track = (uint)i + 1;
            });
        }

        await ScanAsync();
        return [.. titles.Select(title => _tracks[title.ToString()])];
    }

    /// <summary>Takes what plays until <paramref name="seconds"/> have been heard in all.</summary>
    private void HearUntil(double seconds)
    {
        var buffer = new float[480 * 2];
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (_heard.Count / 2 < (int)(seconds * Rate))
        {
            Assert.True(DateTime.UtcNow < deadline, $"timed out after {_heard.Count / 2} frames; {_player.Current}");
            var got = _capture.Drain(buffer.AsSpan(0, Math.Min(480, (int)(seconds * Rate) - (_heard.Count / 2)) * 2));
            _heard.AddRange(buffer.AsSpan(0, got * 2));
            if (got == 0) Thread.Sleep(1);
        }
    }

    private void HearUntilStopped()
    {
        var buffer = new float[480 * 2];
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (_nowPlaying.Current.IsPlayingOrPaused)
        {
            Assert.True(DateTime.UtcNow < deadline, $"timed out; {_player.Current}");
            var got = _capture.Drain(buffer);
            _heard.AddRange(buffer.AsSpan(0, got * 2));
            if (got == 0) Thread.Sleep(1);
        }
    }

    private const int CutFrames = Rate / 200;

    /// <summary>Seeks, and hears the cut of 5 ms that ends the old place.</summary>
    private void Seek(double seconds)
    {
        _nowPlaying.Seek(TimeSpan.FromSeconds(seconds));
        WaitUntil(() => _nowPlaying.Current.Position == TimeSpan.FromSeconds(seconds), "it is there");
        HearUntil((_heard.Count / 2 + CutFrames) / (double)Rate);
    }

    private static void WaitUntil(Func<bool> condition, string what) =>
        Assert.True(SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(20)), $"timed out waiting until {what}");

    /// <summary>What was heard is the tone from its start, or from the start of each <paramref name="round"/> of so many seconds again.</summary>
    /// <param name="from">Which frame of the tone was heard first.</param>
    private void AssertHeardTone(double seconds, double? round = null, int from = 0)
    {
        var frames = (int)(seconds * Rate);
        Assert.Equal(frames, _heard.Count / 2);
        var tone = new float[(int)((round ?? seconds) * Rate) * 2];
        EncodedMedia.Tone(tone, from, tone.Length / 2, Rate);
        for (var start = 0; start < frames; start += tone.Length / 2) AssertSame(tone, start, "it is not the tone");
    }

    /// <summary>What was heard from frame <paramref name="start"/> on is <paramref name="expected"/>, as far as it goes.</summary>
    private void AssertSame(float[] expected, int start, string what)
    {
        var count = Math.Min(expected.Length, _heard.Count - (start * 2));
        for (var i = 0; i < count; i++) Assert.True(Math.Abs(_heard[(start * 2) + i] - expected[i]) < 0.001f, $"{what} at frame {start + (i / 2)}");
    }

    private static string? Title(NowPlayingSnapshot snapshot) => snapshot.Playing?.Fields[FieldCode.Title].Text;

    private string Started() =>
        string.Concat(_recorder.Seen.Select(seen => seen.Snapshot.Playing).OfType<PlayingEntry>()
            .Aggregate(new List<PlayingEntry>(), (played, playing) =>
            {
                if (played.Count == 0 || !ReferenceEquals(played[^1], playing)) played.Add(playing);
                return played;
            })
            .Select(playing => playing.Fields[FieldCode.Title].Text));

    private void AssertNeverStopped() => Assert.DoesNotContain(_recorder.Seen, seen => seen.Snapshot.State != PlayerState.Playing && seen.Snapshot.Playing is not null);

    [Fact]
    public async Task The_next_entry_is_prepared_near_the_end_and_everything_switches_at_the_join()
    {
        await _nowPlaying.PlayNowAsync(await AddToneAsync("ABC", 5), 0);
        HearUntil(1.4);
        _recorder.WaitFor(snapshot => snapshot.Position == TimeSpan.FromSeconds(1.4));
        await _nowPlaying.QueueLastAsync([]); // all that this led to has run
        Assert.Empty(_watched.Asked);

        HearUntil(1.6);
        WaitUntil(() => _watched.Ready == 1, "B is prepared");
        Assert.Equal("A", Title(_nowPlaying.Current));

        HearUntil(5.1);
        var joined = _recorder.WaitFor(snapshot => Title(snapshot) == "B");
        Assert.Equal((PlayerState.Playing, TimeSpan.FromSeconds(5), "C"), (joined.State, joined.Duration, Path.GetFileNameWithoutExtension(joined.Next!.Path)));
        Assert.InRange(joined.Position, TimeSpan.Zero, TimeSpan.FromSeconds(0.1));

        HearUntil(7);
        WaitUntil(() => _watched.Ready == 2, "C is prepared");
        HearUntil(10.1);
        _recorder.WaitFor(snapshot => Title(snapshot) == "C");
        AssertNeverStopped();
        HearUntilStopped();

        AssertHeardTone(15);
        Assert.Equal("ABC", Started());
        Assert.Equal(["B", "C"], _watched.Asked);
        Assert.Equal("C", Title(_nowPlaying.Current));
    }

    [Theory]
    [InlineData(RepeatMode.One, "AAA")]
    [InlineData(RepeatMode.All, "ABA")]
    public async Task Repeat_joins_the_track_to_itself_and_the_last_to_the_first(RepeatMode repeat, string expected)
    {
        _nowPlaying.SetRepeat(repeat);
        await _nowPlaying.PlayNowAsync(await AddToneAsync("AB", 4), 0);

        for (var i = 1; i <= 2; i++)
        {
            HearUntil((i * 4) - 3);
            WaitUntil(() => _watched.Ready == i, "the next is prepared");
            HearUntil((i * 4) + 0.1);
            WaitUntil(() => Started().Length == i + 1, "it plays");
        }

        AssertNeverStopped();
        Assert.Equal(expected, Started());
        AssertHeardTone(8.1, round: repeat == RepeatMode.One ? 4 : 8);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task At_a_stop_after_current_and_at_the_end_of_the_list_nothing_is_cut_or_prepared(bool stopsAfter)
    {
        var tracks = await AddToneAsync("AB", 4);
        await _nowPlaying.PlayNowAsync(stopsAfter ? tracks : [tracks[0]], 0);
        if (stopsAfter) _nowPlaying.ToggleStopAfterCurrent();
        await _nowPlaying.QueueLastAsync([]);

        HearUntilStopped();

        AssertHeardTone(4);
        Assert.Empty(_watched.Asked);
        Assert.Equal("A", Title(_nowPlaying.Current));
    }

    [Fact]
    public async Task Tracks_shorter_than_the_lead_play_in_full_and_in_order()
    {
        await _nowPlaying.PlayNowAsync(await AddToneAsync("ABCDEFGH", 1.25), 0);

        HearUntilStopped();

        AssertHeardTone(10);
        Assert.Equal("ABCDEFGH", Started());
    }

    [Fact]
    public async Task An_entry_that_cannot_open_is_passed_over_and_the_one_after_it_joins()
    {
        var tracks = await AddToneAsync("ADBC", 4); // B and C hold what comes after D
        await File.WriteAllTextAsync(Path.Combine(_music, "B.flac"), "not audio", TestContext.Current.CancellationToken);
        File.Delete(Path.Combine(_music, "C.flac"));
        await _nowPlaying.PlayNowAsync([tracks[0], tracks[2], tracks[3], tracks[1]], 0);

        HearUntil(1);
        WaitUntil(() => _watched.Ready == 1, "D is prepared");
        Assert.Null(_nowPlaying.Current.PassedOver);
        HearUntil(4.1);

        var joined = _recorder.WaitFor(snapshot => Title(snapshot) == "D");
        Assert.Equal("C.flac", Path.GetFileName(joined.PassedOver!.Path));
        Assert.Equal(["B", "D"], _watched.Asked);
        AssertNeverStopped();
        AssertHeardTone(4.1);
    }

    [Fact]
    public async Task Seeking_near_the_end_and_back_starts_the_next_entry_once_and_not_early()
    {
        await _nowPlaying.PlayNowAsync(await AddToneAsync("AB", 8), 0);
        for (var i = 1; i <= 2; i++)
        {
            Seek(7.5);
            WaitUntil(() => _watched.Ready == i, "B is prepared");
            Seek(1);
            await _nowPlaying.QueueLastAsync([]);
        }

        HearUntilStopped();

        // After the cuts (fewer when a seek comes before the last one is over) the rest of A and all of B.
        Assert.InRange((_heard.Count / 2) - (15 * Rate), CutFrames, 4 * CutFrames);
        _heard.RemoveRange(0, _heard.Count - ((15 * Rate) - CutFrames) * 2); // without the fade in, too
        AssertHeardTone(15 - (CutFrames / (double)Rate), from: Rate + CutFrames);
        Assert.Equal("AB", Started());
    }

    [Fact]
    public async Task An_entry_that_could_not_open_is_tried_again_when_playback_resumes()
    {
        await _nowPlaying.PlayNowAsync(await AddToneAsync("ABC", 4), 0);
        await _nowPlaying.QueueLastAsync([]);
        var away = await PassOverBAsync(() => HearUntil(1));

        _nowPlaying.Pause();
        WaitUntil(() => _nowPlaying.Current.State == PlayerState.Paused, "it is paused");
        HearUntil(1.5); // the fade
        File.Move(away, Path.Combine(_music, "B.flac"));
        _nowPlaying.Play();

        WaitUntil(() => _watched.Asked[^1] == "B" && _watched.Ready == 2, "B is prepared");
        HearUntil(4.1);
        _recorder.WaitFor(snapshot => Title(snapshot) == "B");
        Assert.Null(_nowPlaying.Current.PassedOver);
    }

    [Fact]
    public async Task An_entry_that_could_not_open_is_tried_again_after_a_seek_back()
    {
        await _nowPlaying.PlayNowAsync(await AddToneAsync("ABC", 8), 0);
        var away = await PassOverBAsync(() => Seek(7.5));

        Seek(1);
        File.Move(away, Path.Combine(_music, "B.flac"));
        await _nowPlaying.QueueLastAsync([]);
        Seek(7.5);

        WaitUntil(() => _watched.Asked[^1] == "B" && _watched.Ready == 2, "B is prepared");
    }

    /// <summary>Takes B's file away, has <paramref name="nearEnd"/> bring A near its end, and waits until C is prepared instead.</summary>
    /// <returns>Where the file is now.</returns>
    private async Task<string> PassOverBAsync(Action nearEnd)
    {
        var away = Path.Combine(_folder, "B.flac");
        File.Move(Path.Combine(_music, "B.flac"), away);
        nearEnd();
        WaitUntil(() => _watched.Ready == 1, "C is prepared");
        await _nowPlaying.QueueLastAsync([]);
        Assert.Equal(["C"], _watched.Asked);
        return away;
    }

    [Fact]
    public async Task What_is_queued_after_the_next_entry_was_prepared_plays_instead_of_it()
    {
        var tracks = await AddToneAsync("ACB", 4);
        await _nowPlaying.PlayNowAsync([tracks[0], tracks[2]], 0);
        HearUntil(1);
        WaitUntil(() => _watched.Ready == 1, "B is prepared");

        await _nowPlaying.QueueNextAsync([tracks[1]]);
        WaitUntil(() => _watched.Ready == 2, "C is prepared");
        HearUntil(4.1);

        _recorder.WaitFor(snapshot => Title(snapshot) == "C");
        AssertHeardTone(4.1);
        Assert.Equal("AC", Started());
        AssertNeverStopped();
    }

    [Fact]
    public async Task A_file_opened_again_because_the_output_is_stuck_is_not_taken_for_the_next()
    {
        await _nowPlaying.PlayNowAsync(await AddToneAsync("ABC", 2), 0);
        WaitUntil(() => _watched.Ready == 1, "B is prepared");
        HearUntil(0.1);
        _nowPlaying.Next();
        await _nowPlaying.QueueLastAsync([]);

        _time.Advance(TimeSpan.FromSeconds(3)); // nothing takes what fades out

        WaitUntil(() => _watched.Ready == 2, "C is prepared to follow B");
        await _nowPlaying.QueueLastAsync([]);
        Assert.Equal("B", Title(_nowPlaying.Current));
        Assert.Equal(_player.Current.Path, _nowPlaying.Current.Playing!.Entry.Path);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_command_for_the_entry_that_has_just_ended_is_not_done_to_the_next(bool seeks)
    {
        await _nowPlaying.PlayNowAsync(await AddToneAsync("ABC", 4), 0);

        await AskJustAfterTheJoinAsync(() =>
        {
            if (seeks) _nowPlaying.Seek(TimeSpan.FromSeconds(3));
            else _nowPlaying.Next();
        });

        Assert.Equal("B", Title(_nowPlaying.Current));
        Assert.True(_nowPlaying.Current.Position < TimeSpan.FromSeconds(1));
        HearUntil(4.5);
        AssertHeardTone(4.5);
    }

    [Fact]
    public async Task Next_several_times_while_a_file_is_slow_to_open_ends_on_the_last_one_asked_for()
    {
        const double Seconds = 6;
        _nowPlaying.SetCrossfade(On with { WhenSkipping = true });
        await _nowPlaying.PlayNowAsync(await AddToneAsync("ABCDE", Seconds), 0);
        HearUntil(1);
        using var opening = new SemaphoreSlim(0);
        using var mayOpen = new ManualResetEventSlim();
        var opened = new List<string>();
        _watched.Opening = title =>
        {
            opened.Add(title);
            opening.Release();
            Assert.True(mayOpen.Wait(TimeSpan.FromSeconds(20)));
        };

        _nowPlaying.Next();
        Assert.True(await opening.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken));
        _nowPlaying.Next();
        _nowPlaying.Next();
        HearUntil(1.5); // A goes on while B opens
        AssertHeardTone(1.5);
        Assert.Equal("A", Title(_nowPlaying.Current));
        mayOpen.Set();
        await _nowPlaying.QueueLastAsync([]);
        await _player.HoldNextAsync();
        _player.LetNextStart();

        // D is the one that shows before anything of it is heard. B and C never are, but only because nothing is taken while C and D open: on a
        // device B goes on, and shows, for as long as C takes to open.
        Assert.Equal(("D", TimeSpan.Zero, TimeSpan.FromSeconds(Seconds)), (Title(_nowPlaying.Current), _nowPlaying.Current.Position, _nowPlaying.Current.Duration));
        Assert.Equal(["B", "C", "D"], opened);
        HearUntil(1.5 + Period + 0.5);
        AssertNeverStopped();
        var tone = new float[Rate / 4 * 2];
        EncodedMedia.Tone(tone, (3 * (int)(Seconds * Rate)) + (int)((Period + 0.25) * Rate), Rate / 4, Rate);
        AssertSame(tone, (int)((1.5 + Period + 0.25) * Rate), "it is not D alone");
        Assert.Equal("ABCD", Started());
    }

    [Theory]
    [InlineData("XYYZ", "B")] // the join was the step to the next album
    [InlineData("XXYZ", "C")] // it was not
    public async Task Next_album_asked_for_as_an_entry_ends_moves_one_album_on(string albums, string expected)
    {
        await _nowPlaying.PlayNowAsync(await AddToneAsync("ABCD", 4, albums), 0);

        await AskJustAfterTheJoinAsync(_nowPlaying.NextAlbum);

        Assert.Equal(expected, Title(_nowPlaying.Current));
    }

    /// <summary>Gives <paramref name="command"/> once B has followed A by itself, but before Now Playing has heard of that.</summary>
    private async Task AskJustAfterTheJoinAsync(Action command)
    {
        HearUntil(1);
        WaitUntil(() => _watched.Ready == 1, "B is prepared");
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        void Hold(object? sender, NowPlayingSnapshot snapshot)
        {
            _nowPlaying.Changed -= Hold;
            held.Set();
            release.Wait(TimeSpan.FromSeconds(20));
        }

        _nowPlaying.Changed += Hold;
        HearUntil(1.1); // for a new position: during a command the next Entry would be held
        Assert.True(held.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.Equal("A", Title(_nowPlaying.Current));
        HearUntil(4.1); // B has joined, but Now Playing has not heard of it

        command();
        release.Set();
        await _nowPlaying.QueueLastAsync([]);
        await _nowPlaying.QueueLastAsync([]);
    }
}
