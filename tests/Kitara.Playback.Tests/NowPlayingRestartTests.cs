using Kitara.Audio;
using Kitara.Audio.Tests;
using Kitara.Fields;
using Kitara.Library;
using Kitara.Settings.Tests;
using Kitara.Tags;
using Kitara.Tags.Tests;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Playback.Tests;

/// <summary>
/// The <b>Now Playing list</b> across restarts: each session is a real <b>Library</b>, player and
/// Now Playing over the same folder, closed in the order Kitara closes them.
/// </summary>
public sealed class NowPlayingRestartTests : IDisposable
{
    private readonly string _folder = TestMedia.TempFolder();
    private readonly string _music;
    private Session? _session;

    public NowPlayingRestartTests() => _music = Directory.CreateDirectory(Path.Combine(_folder, "music")).FullName;

    public void Dispose()
    {
        _session?.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    private sealed class Session : IDisposable
    {
        private readonly AudioEngine _engine;
        private readonly Player _player;

        public Session(string libraryFolder, StartUpMode startUp, TimeProvider? time, IReadOnlyList<CaptureDevice>? devices, AudioDevice? chosen)
        {
            if (devices is not null) Output.Devices = devices;
            Library = SqliteLibrary.Open(libraryFolder, new TagReader(), NullLogger<SqliteLibrary>.Instance);
            _engine = new AudioEngine(Output, NullLogger<AudioEngine>.Instance);
            Engine = new BreakingEngine(_engine);
            _player = new Player(Engine, NullLogger<Player>.Instance);
            _player.SetOutputDevice(chosen, isExclusive: chosen is not null);
            NowPlaying = new NowPlaying(_player, Library, NullLogger<NowPlaying>.Instance, startUp: startUp, time: time);
            Recorder = new NowPlayingRecorder(NowPlaying);
        }

        public CaptureAudioOutput Output { get; } = new();

        public BreakingEngine Engine { get; }

        public SqliteLibrary Library { get; }

        public NowPlaying NowPlaying { get; }

        public NowPlayingRecorder Recorder { get; }

        public NowPlayingSnapshot Now => NowPlaying.Current;

        public IPlayer Player => _player;

        public string? PlayerPath => _player.Current.Path;

        /// <summary>Waits until the saved list is back.</summary>
        public NowPlayingSnapshot Restored()
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (Now.Entries.Count == 0)
            {
                Assert.True(DateTime.UtcNow < deadline, "the list was not restored");
                Thread.Sleep(1);
            }

            return Now;
        }

        /// <summary>Waits until the Library holds what playback was doing.</summary>
        public async Task WaitUntilSavedAsync(SavedPlaybackState state, double seconds)
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while ((await Library.ReadNowPlayingAsync(TestContext.Current.CancellationToken)).Playback is var saved
                && (saved.State, saved.Position) != (state, TimeSpan.FromSeconds(seconds)))
            {
                Assert.True(DateTime.UtcNow < deadline, $"{state} at {seconds} s was not saved; {saved} is");
                await Task.Delay(1, TestContext.Current.CancellationToken);
            }
        }

        /// <summary>Seeks, and waits until it is there.</summary>
        public void SeekTo(double seconds)
        {
            NowPlaying.Seek(TimeSpan.FromSeconds(seconds));
            Recorder.WaitFor(s => s.Position == TimeSpan.FromSeconds(seconds));
        }

        /// <summary>Takes what plays from the output until playback stops.</summary>
        public void PlayOut()
        {
            NowPlaying.Settle(_player);
            Output.PlayOut(() => Now.State == PlayerState.Stopped, "playback has stopped", () => $"the player: {_player.Current}; Now Playing: {Now.State}");
        }

        /// <summary>Ends as a killed process does: nothing more reaches the Library.</summary>
        public void Crash()
        {
            Library.Dispose();
            Dispose();
        }

        public void Dispose()
        {
            Recorder.Dispose();
            NowPlaying.Dispose();
            _player.Dispose();
            _engine.Dispose();
            Output.Dispose();
            Library.Dispose();
        }
    }

    /// <summary>Closes the running session, then starts the next one over the Library in the folder.</summary>
    private Session Start(string library = "library", StartUpMode startUp = StartUpMode.DoNothing, TimeProvider? time = null,
        IReadOnlyList<CaptureDevice>? devices = null, AudioDevice? chosen = null)
    {
        _session?.Dispose();
        return _session = new Session(Path.Combine(_folder, library), startUp, time, devices, chosen);
    }

    /// <summary>Ends the running session without a clean exit, then starts the next one.</summary>
    private Session StartAfterCrash(StartUpMode startUp)
    {
        _session!.Crash();
        _session = null;
        return Start(startUp: startUp);
    }

    /// <summary>Adds an MP3 of 3 s per title to the running session's Library.</summary>
    private async Task<IReadOnlyList<TrackId>> AddTracksAsync(params string[] titles)
    {
        for (var i = 0; i < titles.Length; i++)
        {
            TaggedMedia.Mp3(_music, titles[i] + ".mp3", new TestTags(Title: titles[i], Artist: "Artist", Album: "Album", TrackNo: (uint)(i + 1)));
        }

        await _session!.Library.ScanAsync([_music], TestContext.Current.CancellationToken);
        return (await _session.Library.ReadTrackListAsync(new TrackListQuery([FieldCode.Title]), TestContext.Current.CancellationToken)).Tracks;
    }

    private string Mp3(string title) => Path.Combine(_music, title + ".mp3");

    private static int IndexIn(NowPlayingSnapshot snapshot, Entry entry) => snapshot.Entries.ToList().IndexOf(entry);

    private static string? Title(NowPlayingSnapshot snapshot) => snapshot.Playing?.Fields[FieldCode.Title].Text;

    [Fact]
    public async Task The_list_comes_back_with_the_last_entry_stopped_at_its_start_and_play_starts_it()
    {
        var first = Start();
        var tracks = await AddTracksAsync("One", "Two", "Three");
        await first.NowPlaying.PlayNowAsync([tracks[1], tracks[2], tracks[1], tracks[0]], 2); // the second "Two"
        first.NowPlaying.Seek(TimeSpan.FromSeconds(2));
        first.Recorder.WaitFor(s => s.Position == TimeSpan.FromSeconds(2));

        var second = Start();

        var now = second.Restored();
        Assert.Equal([tracks[1], tracks[2], tracks[1], tracks[0]], now.Entries.Select(entry => entry.Track!.Value));
        Assert.Equal([Mp3("Two"), Mp3("Three"), Mp3("Two"), Mp3("One")], now.Entries.Select(entry => entry.Path));
        Assert.Equal(now.Entries[2], now.Playing!.Entry);
        Assert.Equal("Two", Title(now));
        Assert.Equal("Artist", now.Playing.Fields[FieldCode.Artist].Text);
        Assert.Equal(PlayerState.Stopped, now.State);
        Assert.Equal(TimeSpan.Zero, now.Position);
        Assert.Equal(3, now.Duration.TotalSeconds, 0.2);
        Assert.True(now.HasPlayableEntry);
        Assert.Equal(now.Entries[3], now.Next);
        Assert.Null(second.PlayerPath); // nothing is opened before Play

        second.NowPlaying.Play();

        var playing = second.Recorder.WaitFor(s => s.State == PlayerState.Playing);
        Assert.Equal(now.Entries[2], playing.Playing!.Entry);
        Assert.Equal(TimeSpan.Zero, playing.Position);
    }

    [Fact]
    public async Task What_playback_was_doing_at_exit_is_saved()
    {
        var first = Start();
        var tracks = await AddTracksAsync("One", "Two");
        await first.NowPlaying.PlayNowAsync(tracks, 1);
        first.NowPlaying.Pause();
        first.Recorder.WaitFor(s => s.State == PlayerState.Paused);
        first.NowPlaying.Seek(TimeSpan.FromSeconds(2));
        first.Recorder.WaitFor(s => s.Position == TimeSpan.FromSeconds(2));
        first.Dispose();
        _session = null;

        using (var library = SqliteLibrary.Open(Path.Combine(_folder, "library"), new TagReader(), NullLogger<SqliteLibrary>.Instance))
        {
            Assert.Equal(
                new SavedPlayback(1, Mp3("Two"), TimeSpan.FromSeconds(2), SavedPlaybackState.Paused),
                (await library.ReadNowPlayingAsync(TestContext.Current.CancellationToken)).Playback);
        }
    }

    [Fact]
    public async Task The_entry_that_next_moved_to_is_the_current_one_after_a_restart()
    {
        var first = Start();
        await first.NowPlaying.PlayNowAsync(await AddTracksAsync("One", "Two", "Three"), 0);
        first.NowPlaying.Next();
        first.Recorder.WaitFor(s => s.State == PlayerState.Playing && Title(s) == "Two");

        Assert.Equal("Two", Title(Start().Restored()));
    }

    [Theory]
    [InlineData(false, new[] { "Three", "Four", "Two" })]
    [InlineData(true, new[] { "Four", "Three", "Two" })] // Three was queued before the playing Entry started
    public async Task Queue_next_goes_where_it_would_have_gone_without_the_restart(bool moved, string[] expected)
    {
        var first = Start();
        var tracks = await AddTracksAsync("One", "Two", "Three", "Four");
        var byTitle = await first.Library.ReadFieldsAsync(tracks, [FieldCode.Title], TestContext.Current.CancellationToken);
        TrackId Track(string title) => byTitle.Single(pair => pair.Value[FieldCode.Title].Text == title).Key;
        await first.NowPlaying.PlayNowAsync([Track("One"), Track("Two")], 0);
        await first.NowPlaying.QueueNextAsync(moved ? [Track("One"), Track("Three")] : [Track("Three")]);
        if (moved) first.NowPlaying.Next();

        var second = Start();
        second.Restored();
        await second.NowPlaying.QueueNextAsync([Track("Four")]);

        Assert.Equal(expected[..2].Select(Mp3), second.Now.Queued.Select(entry => entry.Path));
        Assert.Equal(expected.Select(Mp3), second.Now.Upcoming.Select(entry => entry.Path));
    }

    [Fact]
    public async Task Play_after_a_stop_at_an_entrys_end_and_a_restart_starts_what_follows_it()
    {
        var first = Start();
        await first.NowPlaying.PlayNowAsync(await AddTracksAsync("One", "Three", "Two"), 0);
        first.NowPlaying.ToggleStopAfterCurrent();
        first.PlayOut();

        for (var restart = 0; restart < 2; restart++)
        {
            var next = Start(startUp: StartUpMode.ResumePlayback);
            var now = next.Restored();
            Assert.Equal((PlayerState.Stopped, "One"), (now.State, Title(now)));
        }

        _session!.NowPlaying.Play();
        _session.Recorder.WaitFor(s => s.State == PlayerState.Playing && Title(s) == "Three");

        var last = Start(); // that one was not at its end
        last.Restored();
        last.NowPlaying.Play();
        last.Recorder.WaitFor(s => s.State == PlayerState.Playing && Title(s) == "Three");
    }

    [Fact]
    public async Task A_file_outside_the_library_comes_back_by_its_path_with_its_own_tags()
    {
        var path = TaggedMedia.Mp3(_folder, "outside.mp3", new TestTags(Title: "Outside", Artist: "Someone"));
        await Start().NowPlaying.PlayFileAsync(path);

        var second = Start();

        var now = second.Restored();
        var entry = Assert.Single(now.Entries);
        Assert.Null(entry.Track);
        Assert.Equal(path, entry.Path);
        Assert.Equal(entry, now.Playing!.Entry);
        Assert.Equal("Outside", Title(now));
        Assert.Equal("Someone", now.Playing.Fields[FieldCode.Artist].Text);
        Assert.Equal(3, now.Duration.TotalSeconds, 0.2);
    }

    [Fact]
    public async Task Album_jumps_know_the_albums_of_restored_files_outside_the_library()
    {
        string[] paths =
        [
            TaggedMedia.Mp3(_folder, "a1.mp3", new TestTags(Title: "A1", Artist: "Artist", Album: "A")),
            TaggedMedia.Mp3(_folder, "a2.mp3", new TestTags(Title: "A2", Artist: "Artist", Album: "A")),
            TaggedMedia.Mp3(_folder, "b1.mp3", new TestTags(Title: "B1", Artist: "Artist", Album: "B")),
        ];
        await Start().Library.SaveNowPlayingAsync(new SavedNowPlaying(
            [.. paths.Select(path => new SavedEntry(null, path))],
            new SavedPlayback(0, paths[0], TimeSpan.Zero, SavedPlaybackState.Stopped)));
        var second = Start();
        second.Restored();

        second.NowPlaying.NextAlbum();
        second.Recorder.WaitFor(s => s.State == PlayerState.Playing && Title(s) == "B1");
        second.NowPlaying.PreviousAlbum();
        second.Recorder.WaitFor(s => s.State == PlayerState.Playing && Title(s) == "A1");
    }

    [Theory]
    [InlineData(1, "B", 1)] // still there
    [InlineData(0, "B", 1)] // the place holds another file: the first Entry with that file
    [InlineData(9, "B", 1)] // the place is gone
    [InlineData(2, "X", null)] // no Entry has that file
    [InlineData(null, null, null)]
    public async Task The_playing_entry_is_the_saved_one_if_its_path_matches_else_the_first_with_that_path_else_none(int? index, string? path, int? expected)
    {
        await Start().Library.SaveNowPlayingAsync(new SavedNowPlaying(
            [new(null, "A"), new(null, "B"), new(null, "C"), new(null, "B")],
            new SavedPlayback(index, path, TimeSpan.FromSeconds(1), SavedPlaybackState.Playing)));

        var now = Start().Restored();

        Assert.Equal(4, now.Entries.Count);
        Assert.Equal(expected is { } i ? now.Entries[i] : null, now.Playing?.Entry);
        Assert.Equal(expected is null ? PlayerState.NoFile : PlayerState.Stopped, now.State);
    }

    [Fact]
    public async Task Each_library_has_its_own_list()
    {
        var first = Start("first");
        await first.NowPlaying.PlayNowAsync(await AddTracksAsync("One", "Two"), 0);
        var other = Start("second");
        Assert.Empty((await other.Library.ReadNowPlayingAsync(TestContext.Current.CancellationToken)).Entries);
        await other.NowPlaying.PlayFileAsync(Mp3("Two"));

        Assert.Equal([Mp3("One"), Mp3("Two")], Start("first").Restored().Entries.Select(entry => entry.Path));
        Assert.Equal([Mp3("Two")], Start("second").Restored().Entries.Select(entry => entry.Path));
    }

    [Fact]
    public async Task Playback_does_not_wait_for_the_list_to_be_saved_and_the_newest_list_is_the_one_kept()
    {
        var first = Start();
        var tracks = await AddTracksAsync("One", "Two");
        TaggedMedia.Mp3(_music, "Three.mp3", new TestTags(Title: "Three"));
        using var writing = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        first.Library.Changed += (_, _) => // raised on the Library's writer thread, which it holds
        {
            writing.Set();
            release.Wait(TimeSpan.FromSeconds(20));
        };
        var scan = first.Library.ScanAsync([_music], TestContext.Current.CancellationToken);
        Assert.True(writing.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));

        await first.NowPlaying.PlayNowAsync(tracks, 0);
        await first.NowPlaying.PlayNowAsync([tracks[1]], 0);
        await first.NowPlaying.PlayNowAsync([tracks[1], tracks[0]], 1);

        Assert.Equal(PlayerState.Playing, first.Now.State);
        Assert.Empty((await first.Library.ReadNowPlayingAsync(TestContext.Current.CancellationToken)).Entries);
        release.Set();
        await scan;

        var now = Start().Restored();
        Assert.Equal([tracks[1], tracks[0]], now.Entries.Select(entry => entry.Track!.Value));
        Assert.Equal("One", Title(now));
    }

    [Fact]
    public async Task Resume_position_opens_the_last_entry_paused_where_it_was_and_play_goes_on_from_there()
    {
        var first = Start();
        await first.NowPlaying.PlayNowAsync(await AddTracksAsync("One", "Two"), 1);
        first.SeekTo(2);

        var second = Start(startUp: StartUpMode.ResumePosition);

        var now = second.Restored();
        Assert.Equal((PlayerState.Paused, TimeSpan.FromSeconds(2), "Two"), (now.State, now.Position, Title(now)));
        Assert.Equal(3, now.Duration.TotalSeconds, 0.2);
        Assert.Equal(2, now.Entries.Count);
        Assert.DoesNotContain(second.Recorder.Seen, seen => seen.Snapshot.State == PlayerState.Playing);

        second.NowPlaying.TogglePlayPause();
        second.Recorder.WaitFor(s => s.State == PlayerState.Playing && s.Position == TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task A_file_that_breaks_while_it_waits_at_its_position_is_passed_over_by_play()
    {
        var first = Start();
        await first.NowPlaying.PlayNowAsync(await AddTracksAsync("One", "Two"), 0);
        first.SeekTo(2);
        var second = Start(startUp: StartUpMode.ResumePosition);
        Assert.Equal(PlayerState.Paused, second.Restored().State);

        second.Engine.Break(AudioError.CorruptFile);
        second.NowPlaying.TogglePlayPause();

        var playing = second.Recorder.WaitFor(s => s.State == PlayerState.Playing);
        Assert.Equal("Two", Title(playing));
        Assert.Equal(Mp3("One"), playing.PassedOver?.Path);
    }

    [Fact]
    public async Task Resume_playback_plays_on_when_kitara_was_playing_at_exit()
    {
        var first = Start();
        await first.NowPlaying.PlayNowAsync(await AddTracksAsync("One", "Two"), 1);
        first.SeekTo(2);

        var second = Start(startUp: StartUpMode.ResumePlayback);

        // Not by the recorder: it may have started before that listened.
        Assert.True(SpinWait.SpinUntil(() => second.Now.State == PlayerState.Playing, TimeSpan.FromSeconds(10)), "it does not play");
        var playing = second.Now;
        Assert.Equal((TimeSpan.FromSeconds(2), "Two"), (playing.Position, Title(playing)));
    }

    [Fact]
    public async Task Resume_playback_stays_paused_when_kitara_was_paused_at_exit()
    {
        var first = Start();
        await first.NowPlaying.PlayNowAsync(await AddTracksAsync("One", "Two"), 1);
        first.NowPlaying.Pause();
        first.SeekTo(2);

        var second = Start(startUp: StartUpMode.ResumePlayback);

        var now = second.Restored();
        Assert.Equal((PlayerState.Paused, TimeSpan.FromSeconds(2), "Two"), (now.State, now.Position, Title(now)));
        await second.NowPlaying.PlayRandomAsync([]); // whatever start-up asked for has run
        Assert.DoesNotContain(second.Recorder.Seen, seen => seen.Snapshot.State == PlayerState.Playing);
    }

    [Theory]
    [InlineData("One", 0)] // it had not started
    [InlineData("One", 60)] // the file became shorter
    [InlineData("Missing", 2)]
    [InlineData("Broken", 2)]
    public async Task Playback_starts_stopped_when_the_position_cannot_be_restored(string file, double seconds)
    {
        var first = Start();
        await AddTracksAsync("One");
        await File.WriteAllTextAsync(Mp3("Broken"), "not music", TestContext.Current.CancellationToken);
        await first.Library.SaveNowPlayingAsync(new SavedNowPlaying(
            [new(null, Mp3(file)), new(null, Mp3("One"))],
            new SavedPlayback(0, Mp3(file), TimeSpan.FromSeconds(seconds), SavedPlaybackState.Playing)));

        var second = Start(startUp: StartUpMode.ResumePlayback);

        var now = second.Restored();
        await second.NowPlaying.PlayRandomAsync([]);
        Assert.Equal((PlayerState.Stopped, TimeSpan.Zero, Mp3(file)), (second.Now.State, second.Now.Position, second.Now.Playing?.Entry.Path));
        Assert.True(now.HasPlayableEntry); // Play tries it again
        Assert.DoesNotContain(second.Recorder.Seen, seen => seen.Snapshot.State == PlayerState.Playing);
    }

    private static readonly CaptureDevice Headphones = new(new AudioDevice("1", "Headphones"), 48000);

    /// <summary>What there is to play on as Kitara starts, and what is chosen.</summary>
    public enum Devices
    {
        None,
        ChosenIsMissing,
        ChosenIsTaken,
    }

    /// <summary>Starts again with "Two" at 2 s, and nothing that it can play on.</summary>
    private async Task<Session> StartWithoutOutputAsync(StartUpMode startUp, Devices devices)
    {
        var first = Start();
        await first.NowPlaying.PlayNowAsync(await AddTracksAsync("One", "Two"), 1);
        first.SeekTo(2);
        return Start(
            startUp: startUp,
            devices: devices == Devices.ChosenIsTaken ? [Headphones with { IsTaken = true }] : [],
            chosen: devices == Devices.None ? null : Headphones.Device);
    }

    [Theory]
    [InlineData(StartUpMode.ResumePosition, Devices.None)]
    [InlineData(StartUpMode.ResumePosition, Devices.ChosenIsMissing)]
    [InlineData(StartUpMode.ResumePosition, Devices.ChosenIsTaken)]
    [InlineData(StartUpMode.ResumePlayback, Devices.None)]
    [InlineData(StartUpMode.ResumePlayback, Devices.ChosenIsMissing)]
    [InlineData(StartUpMode.ResumePlayback, Devices.ChosenIsTaken)]
    public async Task Without_a_usable_device_the_entry_waits_at_its_position_and_play_goes_on_from_there_once_there_is_one(StartUpMode startUp, Devices devices)
    {
        var second = await StartWithoutOutputAsync(startUp, devices);

        var now = second.Restored();
        await second.NowPlaying.PlayRandomAsync([]); // whatever start-up asked for has run
        now = second.Now;
        Assert.Equal((PlayerState.Paused, TimeSpan.FromSeconds(2), "Two"), (now.State, now.Position, Title(now)));
        Assert.Equal(3, now.Duration.TotalSeconds, 0.2);
        Assert.Equal((null, null, true), (now.LastError, now.PassedOver, now.HasPlayableEntry));
        Assert.Equal(new OutputLoss(devices == Devices.ChosenIsTaken ? "Headphones" : null, IsThere: devices == Devices.ChosenIsTaken), now.OutputLoss);
        await second.WaitUntilSavedAsync(SavedPlaybackState.Paused, 2);

        // In vain, which costs nothing.
        second.NowPlaying.Play();
        second.NowPlaying.Settle(second.Player);
        Assert.Equal((PlayerState.Paused, TimeSpan.FromSeconds(2), now.OutputLoss), (second.Now.State, second.Now.Position, second.Now.OutputLoss));
        Assert.Equal((null, now.Duration), (second.Now.LastError, second.Now.Duration));

        // Nothing starts by itself when there is one.
        second.Output.Devices = [Headphones];
        second.Output.SimulateDefaultDevice(Headphones);
        second.NowPlaying.Settle(second.Player);
        Assert.Equal(PlayerState.Paused, second.Now.State);
        Assert.DoesNotContain(second.Recorder.Seen, seen => seen.Snapshot.State == PlayerState.Playing);

        second.NowPlaying.Play();
        var playing = second.Recorder.WaitFor(s => s.State == PlayerState.Playing);
        Assert.Equal((TimeSpan.FromSeconds(2), "Two", null), (playing.Position, Title(playing), playing.OutputLoss));
    }

    /// <summary>How a device that another program has taken since is found out by Play.</summary>
    public enum Found
    {
        WhenExclusiveIsTriedAgain,
        WhenItDoesNotStart,
        WhenTheMissingOneIsBack,
    }

    [Theory]
    [InlineData(Found.WhenExclusiveIsTriedAgain)]
    [InlineData(Found.WhenItDoesNotStart)]
    [InlineData(Found.WhenTheMissingOneIsBack)]
    public async Task A_device_that_is_taken_just_before_play_leaves_the_entry_paused_at_its_position(Found found)
    {
        var speakers = new CaptureDevice(new AudioDevice("2", "Speakers"), 48000);
        var first = Start();
        await first.NowPlaying.PlayNowAsync(await AddTracksAsync("One", "Two"), 1);
        first.SeekTo(2);
        var second = Start(
            startUp: StartUpMode.ResumePosition,
            devices: found == Found.WhenTheMissingOneIsBack ? [speakers] : [speakers, Headphones with { IsInUse = found == Found.WhenExclusiveIsTriedAgain }],
            chosen: Headphones.Device);
        second.Restored();
        second.NowPlaying.Settle(second.Player);
        Assert.Equal((PlayerState.Paused, TimeSpan.FromSeconds(2), null), (second.Now.State, second.Now.Position, second.Now.OutputLoss));
        second.Output.Devices = [speakers, Headphones with { IsTaken = true }];
        second.Engine.FailsToPlayOnce = found == Found.WhenItDoesNotStart;

        second.NowPlaying.Play();
        second.NowPlaying.Settle(second.Player);

        Assert.Equal((PlayerState.Paused, TimeSpan.FromSeconds(2), null), (second.Now.State, second.Now.Position, second.Now.LastError));
        Assert.Equal(new OutputLoss("Headphones", IsThere: true), second.Now.OutputLoss);
        await second.WaitUntilSavedAsync(SavedPlaybackState.Paused, 2);

        second.Output.Devices = [speakers, Headphones];
        second.NowPlaying.Play();
        var playing = second.Recorder.WaitFor(s => s.State == PlayerState.Playing);
        Assert.Equal((TimeSpan.FromSeconds(2), "Two", null), (playing.Position, Title(playing), playing.OutputLoss));
    }

    [Theory]
    [InlineData(StartUpMode.ResumePosition)]
    [InlineData(StartUpMode.ResumePlayback)]
    public async Task A_position_without_a_usable_device_is_kept_over_another_restart(StartUpMode startUp)
    {
        var second = await StartWithoutOutputAsync(startUp, Devices.ChosenIsTaken);
        second.Restored();
        second.NowPlaying.Seek(TimeSpan.FromSeconds(1));
        second.Recorder.WaitFor(s => s.Position == TimeSpan.FromSeconds(1));

        var now = Start(startUp: startUp).Restored();

        Assert.Equal((PlayerState.Paused, TimeSpan.FromSeconds(1), null), (now.State, now.Position, now.OutputLoss));
    }

    [Fact]
    public async Task A_position_after_the_end_of_the_file_is_not_kept_without_a_device_either()
    {
        await Start().Library.SaveNowPlayingAsync(new SavedNowPlaying(
            [new(null, TaggedMedia.Mp3(_folder, "short.mp3", new TestTags(Title: "Short")))],
            new SavedPlayback(0, Path.Combine(_folder, "short.mp3"), TimeSpan.FromSeconds(60), SavedPlaybackState.Paused)));

        var second = Start(startUp: StartUpMode.ResumePosition, devices: []);

        second.Restored();
        await second.NowPlaying.PlayRandomAsync([]);
        Assert.Equal((PlayerState.Stopped, TimeSpan.Zero, true), (second.Now.State, second.Now.Position, second.Now.HasPlayableEntry));
    }

    [Fact]
    public async Task Clearing_the_list_starts_with_an_empty_one_and_the_old_one_is_gone_for_good()
    {
        var first = Start();
        await first.NowPlaying.PlayNowAsync(await AddTracksAsync("One", "Two"), 1);
        first.SeekTo(2);

        var second = Start(startUp: StartUpMode.ClearList);
        await second.NowPlaying.PlayRandomAsync([]);
        Assert.Empty(second.Now.Entries);
        Assert.Equal((PlayerState.NoFile, null), (second.Now.State, second.Now.Playing));

        var third = Start(startUp: StartUpMode.ResumePlayback);
        await third.NowPlaying.PlayRandomAsync([]);
        Assert.Empty(third.Now.Entries);
        Assert.Equal(SavedPlayback.None, (await third.Library.ReadNowPlayingAsync(TestContext.Current.CancellationToken)).Playback);
    }

    [Fact]
    public async Task The_position_is_saved_every_5_seconds_while_playing()
    {
        var time = new FakeTime();
        var session = Start(time: time);
        await session.NowPlaying.PlayNowAsync(await AddTracksAsync("One"), 0);
        await session.WaitUntilSavedAsync(SavedPlaybackState.Playing, 0);

        session.SeekTo(1);
        time.Advance(TimeSpan.FromSeconds(4.9));
        await session.NowPlaying.PlayRandomAsync([]); // a save asked for by now would be on its way
        await session.Library.SaveNowPlayingAsync(await session.Library.ReadNowPlayingAsync(TestContext.Current.CancellationToken)); // and written
        await session.WaitUntilSavedAsync(SavedPlaybackState.Playing, 0);
        time.Advance(TimeSpan.FromSeconds(0.1));
        await session.WaitUntilSavedAsync(SavedPlaybackState.Playing, 1);

        session.SeekTo(2);
        time.Advance(TimeSpan.FromSeconds(5));
        await session.WaitUntilSavedAsync(SavedPlaybackState.Playing, 2);
    }

    [Fact]
    public async Task Pausing_playing_on_and_stopping_are_saved_at_once()
    {
        var session = Start(time: new FakeTime()); // whose time stands still
        await session.NowPlaying.PlayNowAsync(await AddTracksAsync("One"), 0);
        session.SeekTo(2);

        session.NowPlaying.Pause();
        await session.WaitUntilSavedAsync(SavedPlaybackState.Paused, 2);
        session.NowPlaying.Play();
        await session.WaitUntilSavedAsync(SavedPlaybackState.Playing, 2);
        session.NowPlaying.Stop();
        await session.WaitUntilSavedAsync(SavedPlaybackState.Stopped, 0);
    }

    [Fact]
    public async Task A_position_save_leaves_the_saved_entries_as_they_are()
    {
        var time = new FakeTime();
        var session = Start(time: time);
        await session.NowPlaying.PlayNowAsync(await AddTracksAsync("One"), 0);
        await session.WaitUntilSavedAsync(SavedPlaybackState.Playing, 0);
        await session.Library.SaveNowPlayingAsync(new SavedNowPlaying([new(null, "A mark")], SavedPlayback.None));

        session.SeekTo(2);
        time.Advance(NowPlaying.PositionSaveInterval);

        await session.WaitUntilSavedAsync(SavedPlaybackState.Playing, 2);
        Assert.Equal([new SavedEntry(null, "A mark")], (await session.Library.ReadNowPlayingAsync(TestContext.Current.CancellationToken)).Entries);
    }

    [Fact]
    public async Task Played_entries_that_leave_the_list_are_removed_from_the_saved_one_without_writing_the_others()
    {
        var session = Start(time: new FakeTime());
        await session.NowPlaying.PlayNowAsync(await AddTracksAsync("One", "Two", "Three", "Four"), 0);
        session.NowPlaying.SetKeepPlayed(1);
        session.NowPlaying.Next();
        session.Recorder.WaitFor(s => s.State == PlayerState.Playing && s.Playing!.Entry == s.Entries[1]);
        session.NowPlaying.Pause();
        await session.WaitUntilSavedAsync(SavedPlaybackState.Paused, 0);
        await session.Library.SaveNowPlayingAsync(new SavedNowPlaying([new(null, "a"), new(null, "b"), new(null, "c"), new(null, "d")], SavedPlayback.None));

        session.NowPlaying.Next();

        await session.WaitUntilSavedAsync(SavedPlaybackState.Playing, 0);
        var saved = await session.Library.ReadNowPlayingAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["b", "c", "d"], saved.Entries.Select(entry => entry.Path));
        Assert.Equal(1, saved.Playback.PlayingIndex);
    }

    [Fact]
    public async Task A_list_without_its_older_played_entries_comes_back_with_what_is_queued()
    {
        var first = Start();
        var tracks = await AddTracksAsync("One", "Two", "Three", "Four", "Five");
        first.NowPlaying.SetKeepPlayed(1);
        await first.NowPlaying.PlayNowAsync(tracks, 0);
        await first.NowPlaying.QueueNextAsync([tracks[0], tracks[1], tracks[2]]);
        for (var i = 0; i < 2; i++) first.NowPlaying.Next();
        await first.NowPlaying.PlayRandomAsync([]); // both have run
        var before = first.Now;
        Assert.Equal(6 + 1, before.Entries.Count);
        Assert.Single(before.Queued);

        var now = Start().Restored();

        Assert.Equal(before.Entries.Select(entry => entry.Path), now.Entries.Select(entry => entry.Path));
        Assert.Equal(IndexIn(before, before.Playing!.Entry), IndexIn(now, now.Playing!.Entry));
        Assert.Equal(IndexIn(before, before.Queued[0]), IndexIn(now, Assert.Single(now.Queued)));
    }

    [Fact]
    public async Task Playing_does_not_wait_until_the_list_is_saved()
    {
        var session = Start();
        var tracks = await AddTracksAsync("One", "Two");
        using var writing = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        session.Library.Changed += (_, _) => // raised on the Library's writer thread, which it holds
        {
            writing.Set();
            release.Wait(TimeSpan.FromSeconds(20));
        };
        TaggedMedia.Mp3(_music, "Three.mp3", new TestTags(Title: "Three"));
        var adding = session.Library.ScanAsync([_music], TestContext.Current.CancellationToken);
        Assert.True(writing.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));

        await session.NowPlaying.PlayNowAsync(tracks, 0);
        session.NowPlaying.Next();
        session.Recorder.WaitFor(s => s.State == PlayerState.Playing && s.Playing!.Entry.Track == tracks[1]);

        Assert.Empty((await session.Library.ReadNowPlayingAsync(TestContext.Current.CancellationToken)).Entries);
        release.Set();
        await adding;
        await session.WaitUntilSavedAsync(SavedPlaybackState.Playing, 0);
    }

    [Fact]
    public async Task After_a_crash_playback_resumes_from_the_last_position_save()
    {
        var time = new FakeTime();
        var first = Start(time: time);
        await first.NowPlaying.PlayNowAsync(await AddTracksAsync("One", "Two"), 1);
        first.SeekTo(1);
        time.Advance(NowPlaying.PositionSaveInterval);
        await first.WaitUntilSavedAsync(SavedPlaybackState.Playing, 1);
        first.SeekTo(2); // never saved

        var second = StartAfterCrash(StartUpMode.ResumePlayback);

        // Not by the recorder: it may have started before that listened.
        Assert.True(SpinWait.SpinUntil(() => second.Now.State == PlayerState.Playing, TimeSpan.FromSeconds(10)), "it does not play");
        var playing = second.Now;
        Assert.Equal((TimeSpan.FromSeconds(1), "Two"), (playing.Position, Title(playing)));
        Assert.Equal(2, playing.Entries.Count);
        Assert.InRange(NowPlaying.PositionSaveInterval, TimeSpan.Zero, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task The_queued_entries_come_back_in_play_order_without_those_that_have_played()
    {
        var first = Start();
        var tracks = await AddTracksAsync("A", "B", "W", "X", "Y");
        var (a, b, w, x, y) = (tracks[0], tracks[1], tracks[2], tracks[3], tracks[4]);
        await first.NowPlaying.PlayNowAsync([a, b], 0);
        await first.NowPlaying.QueueNextAsync([x, y]);
        first.NowPlaying.Next();
        first.Recorder.WaitFor(s => s.State == PlayerState.Playing && Title(s) == "X");
        await first.NowPlaying.QueueNextAsync([w]);

        var second = Start();

        var now = second.Restored();
        Assert.Equal("X", Title(now));
        Assert.Equal([a, x, w, y, b], now.Entries.Select(entry => entry.Track!.Value));
        Assert.Equal([now.Entries[2], now.Entries[3]], now.Queued);
        Assert.Equal(now.Entries[2], now.Next);

        // Moving on changes only what is queued, which is saved too.
        second.NowPlaying.Next();
        second.Recorder.WaitFor(s => s.State == PlayerState.Playing && Title(s) == "W");
        var third = Start();
        Assert.Equal([y], third.Restored().Queued.Select(entry => entry.Track!.Value));

        // Going back from the restored Entry keeps it before what is queued after it.
        third.NowPlaying.Previous();
        third.Recorder.WaitFor(s => s.State == PlayerState.Playing && Title(s) == "X");
        Assert.Equal([w, y], third.Now.Queued.Select(entry => entry.Track!.Value));
    }
    [Fact]
    public async Task The_list_the_playing_entry_the_queue_order_and_the_skip_marks_are_the_same_after_a_restart()
    {
        var first = Start();
        var tracks = await AddTracksAsync("A", "B", "C", "D", "E");
        await first.NowPlaying.PlayNowAsync([tracks[0], tracks[1], tracks[2], tracks[1], tracks[0]], 1);
        await first.NowPlaying.QueueNextAsync([tracks[3]]);
        first.NowPlaying.Next(); // plays D
        await first.NowPlaying.QueueNextAsync([tracks[4], tracks[2]]);
        first.NowPlaying.Previous(); // D is queued again, in front
        first.NowPlaying.ToggleSkip([first.Now.Entries[0].Id, first.Now.Entries[^2].Id]);
        await first.NowPlaying.QueueNextAsync([]);
        var before = Picture(first.Now);
        Assert.Equal("ABDECCBA B queued:2,3,4 skipped:0,6", before);

        var second = Start();
        second.Restored();
        Assert.Equal(before, Picture(second.Now));

        // Only the marks change.
        second.NowPlaying.ToggleSkip([second.Now.Entries[0].Id, second.Now.Entries[5].Id, second.Now.Entries[1].Id]);
        await second.NowPlaying.QueueNextAsync([]);
        var changed = Picture(second.Now);
        Assert.EndsWith("skipped:1,5,6", changed);
        var third = Start();
        third.Restored();
        Assert.Equal(changed, Picture(third.Now));

        // A queued one leaves the queue with it.
        third.NowPlaying.ToggleSkip([third.Now.Entries[3].Id, third.Now.Entries[1].Id]);
        await third.NowPlaying.QueueNextAsync([]);
        var last = Picture(third.Now);
        Assert.EndsWith("queued:2,4 skipped:3,5,6", last);
        var fourth = Start();
        fourth.Restored();
        Assert.Equal(last, Picture(fourth.Now));

        // The titles, the playing Entry's, the places of the queued ones in play order and of the skipped.
        static string Picture(NowPlayingSnapshot now)
        {
            var ids = now.Entries.Select(entry => entry.Id).ToList();
            return $"{string.Concat(now.Entries.Select(entry => Path.GetFileNameWithoutExtension(entry.Path)))} {Title(now)} "
                + $"queued:{string.Join(",", now.Queued.Select(entry => ids.IndexOf(entry.Id)))} "
                + $"skipped:{string.Join(",", now.Skipped.Select(id => ids.IndexOf(id)).Order())}";
        }
    }
}
