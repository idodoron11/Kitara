using Kitara.Audio;
using Kitara.Audio.Tests;
using Kitara.Fields;
using Kitara.Library;
using Kitara.Tags.Tests;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Playback.Tests;

/// <summary>
/// The <b>Now Playing list</b> through its public interface, with the real player and Audio engine
/// over capture output and a real <b>Library</b> in a temporary folder.
/// </summary>
public sealed partial class NowPlayingTests : NowPlayingTestBase
{
    private readonly NowPlaying _nowPlaying;
    private readonly NowPlayingRecorder _recorder;

    public NowPlayingTests()
    {
        _nowPlaying = new NowPlaying(_player, _library, NullLogger<NowPlaying>.Instance);
        _recorder = new NowPlayingRecorder(_nowPlaying);
    }

    public override void Dispose()
    {
        _recorder.Dispose();
        _nowPlaying.Dispose();
        base.Dispose();
    }

    /// <summary>Adds an MP3 per title to the Library (Artist "Artist") and returns the Tracks in that order.</summary>
    private async Task<IReadOnlyList<TrackId>> AddTracksAsync(params string[] titles)
    {
        for (var i = 0; i < titles.Length; i++)
        {
            TaggedMedia.Mp3(_music, titles[i] + ".mp3", new TestTags(Title: titles[i], Artist: "Artist", Album: "Album", TrackNo: (uint)(i + 1)));
        }

        return await ScanAsync();
    }

    private static string? Title(NowPlayingSnapshot snapshot) => snapshot.Playing?.Fields[FieldCode.Title].Text;

    private static bool Plays(NowPlayingSnapshot snapshot, string title) => snapshot.State == PlayerState.Playing && Title(snapshot) == title;

    /// <summary>The titles that played, in order, each once per time it started.</summary>
    private string[] Started() =>
        [.. _recorder.Seen.Select(s => s.Snapshot).Where(s => s.State == PlayerState.Playing)
            .Aggregate(new List<PlayingEntry>(), (played, s) =>
            {
                if (played.Count == 0 || !ReferenceEquals(played[^1], s.Playing)) played.Add(s.Playing!);
                return played;
            })
            .Select(p => p.Fields[FieldCode.Title].Text!)];

    [Fact]
    public async Task A_volume_change_is_heard_while_Now_Playing_is_busy()
    {
        await _nowPlaying.PlayFileAsync(TestMedia.WriteToneWav(_folder, "tone.wav", 48000, 3 * 48000));
        var samples = new float[4800 * 2];
        Assert.Equal(4800, _capture.Drain(samples));
        Assert.Contains(samples, sample => sample > 0.3f);

        WhileHeld(() =>
        {
            _nowPlaying.SetVolume(0);
            var taken = 0; // the producer may still be filling the ring after the seek
            Assert.True(SpinWait.SpinUntil(() => (taken += _capture.Drain(samples.AsSpan(taken * 2))) == 4800, TimeSpan.FromSeconds(10)));
            Assert.All(samples[(240 * 2)..], sample => Assert.Equal(0f, sample)); // after the 5 ms glide
        });
    }

    /// <summary>Holds Now Playing's thread while <paramref name="meanwhile"/> runs, so what it queues waits behind this.</summary>
    private void WhileHeld(Action meanwhile)
    {
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        EventHandler<NowPlayingSnapshot> hold = (_, s) =>
        {
            if (held.IsSet || s.State != PlayerState.Playing || s.Position != TimeSpan.FromSeconds(1)) return;
            held.Set();
            release.Wait(TimeSpan.FromSeconds(20));
        };
        _nowPlaying.Changed += hold;
        _nowPlaying.Seek(TimeSpan.FromSeconds(1));
        Assert.True(held.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        _capture.PlayOut(() => _engine.Position > TimeSpan.FromSeconds(1), "it plays at the new place", () => Describe(_nowPlaying));
        meanwhile();
        release.Set();
        _nowPlaying.Changed -= hold;
    }

    [Fact]
    public void A_new_now_playing_list_is_empty_and_nothing_plays()
    {
        Assert.Empty(_nowPlaying.Current.Entries);
        Assert.Null(_nowPlaying.Current.Playing);
        Assert.Null(_nowPlaying.Current.Next);
        Assert.Equal(PlayerState.NoFile, _nowPlaying.Current.State);

        _nowPlaying.Next();
        _nowPlaying.TogglePlayPause();
        _nowPlaying.Dispose(); // runs what is queued

        Assert.Equal(PlayerState.NoFile, _player.Current.State);
    }

    [Fact]
    public async Task Play_now_fills_the_list_with_the_tracks_and_starts_at_the_chosen_one()
    {
        var tracks = await AddTracksAsync("One", "Two", "Three");

        await _nowPlaying.PlayNowAsync(tracks, 1);

        var now = _nowPlaying.Current;
        Assert.Equal(PlayerState.Playing, now.State);
        Assert.Equal(tracks, now.Entries.Select(entry => entry.Track!.Value));
        Assert.Equal(now.Entries[1], now.Playing!.Entry);
        Assert.Equal(tracks[1], now.Playing.Entry.Track);
        Assert.Equal(Path.Combine(_music, "Two.mp3"), now.Playing.Entry.Path);
        Assert.Equal(now.Playing.Entry.Path, _player.Current.Path);
        Assert.Equal("Two", Title(now));
        Assert.Equal("Artist", now.Playing.Fields[FieldCode.Artist].Text);
        Assert.Equal(3, now.Duration.TotalSeconds, 0.2);
        Assert.True(_capture.Drain(new float[4800 * 2]) > 0, "the output receives the track's audio");
        Assert.All(_recorder.Seen, seen => Assert.Equal(NowPlaying.ThreadName, seen.Thread));
    }

    [Fact]
    public async Task The_same_track_twice_is_two_entries()
    {
        var tracks = await AddTracksAsync("One");

        await _nowPlaying.PlayNowAsync([tracks[0], tracks[0]], 1);

        var now = _nowPlaying.Current;
        Assert.Equal(2, now.Entries.Select(entry => entry.Id).Distinct().Count());
        Assert.Equal(now.Entries[1].Id, now.Playing!.Entry.Id);
        Assert.Null(now.Next);
    }

    [Fact]
    public async Task It_answers_which_entry_plays_after_the_playing_one()
    {
        var tracks = await AddTracksAsync("One", "Two", "Three");

        await _nowPlaying.PlayNowAsync(tracks, 1);
        Assert.Equal(_nowPlaying.Current.Entries[2], _nowPlaying.Current.Next);

        await _nowPlaying.PlayNowAsync(tracks, 2);
        Assert.Null(_nowPlaying.Current.Next);
    }

    [Fact]
    public async Task When_a_track_ends_the_next_entry_starts_and_the_end_of_the_list_stops_playback()
    {
        var tracks = await AddTracksAsync("One", "Two", "Three");
        await _nowPlaying.PlayNowAsync(tracks, 1);
        var answer = _nowPlaying.Current.Next;

        PlayOut(_nowPlaying, () => _nowPlaying.Current.State == PlayerState.Stopped, "the list has played");

        Assert.Equal(["Two", "Three"], Started());
        Assert.Equal(answer, _nowPlaying.Current.Playing!.Entry);
        Assert.Equal(TimeSpan.Zero, _nowPlaying.Current.Position);
        // Only the end of the list shows as stopped: a change of Track does not.
        Assert.Single(_recorder.Seen, seen => seen.Snapshot.State == PlayerState.Stopped);
    }

    [Fact]
    public async Task Next_starts_the_next_entry_from_any_state_and_does_nothing_at_the_last()
    {
        var tracks = await AddTracksAsync("One", "Two", "Three");
        await _nowPlaying.PlayNowAsync(tracks, 0);

        _nowPlaying.Next();
        _recorder.WaitFor(s => Plays(s, "Two"));
        _nowPlaying.Stop();
        _recorder.WaitFor(s => s.State == PlayerState.Stopped && Title(s) == "Two");
        _nowPlaying.Next();
        _recorder.WaitFor(s => Plays(s, "Three"));

        _nowPlaying.Next();
        _nowPlaying.Pause(); // queued after it
        _recorder.WaitFor(s => s.State == PlayerState.Paused && Title(s) == "Three");
        Assert.Equal(["One", "Two", "Three"], Started());
    }

    [Fact]
    public async Task Next_just_before_the_track_ends_moves_one_entry_not_two()
    {
        var tracks = await AddTracksAsync("One", "Two", "Three");
        await _nowPlaying.PlayNowAsync(tracks, 0);

        WhileHeld(() =>
        {
            _nowPlaying.Next();
            _player.HoldNextAsync().GetAwaiter().GetResult(); // the command has reached the player
            _capture.PlayOut(() => _player.Current.HasEnded, "the first track has ended", () => Describe(_nowPlaying));
        });

        _recorder.WaitFor(s => Plays(s, "Two"));
        _nowPlaying.Pause();
        _recorder.WaitFor(s => s.State == PlayerState.Paused);
        Assert.Equal(["One", "Two"], Started());
    }

    [Fact]
    public async Task Stop_just_before_the_track_ends_does_not_start_the_next_entry()
    {
        var tracks = await AddTracksAsync("One", "Two");
        await _nowPlaying.PlayNowAsync(tracks, 0);

        WhileHeld(() =>
        {
            _nowPlaying.Stop();
            _player.HoldNextAsync().GetAwaiter().GetResult(); // the command has reached the player
            _capture.PlayOut(() => _player.Current.HasEnded, "the first track has ended", () => Describe(_nowPlaying));
        });

        _recorder.WaitFor(s => s.State == PlayerState.Stopped);
        _nowPlaying.Dispose(); // runs what is queued
        Assert.Equal("One", Title(_nowPlaying.Current));
        Assert.Equal(["One"], Started());
    }

    [Fact]
    public async Task Stop_keeps_the_entry_and_play_starts_it_again_from_its_start()
    {
        var tracks = await AddTracksAsync("One", "Two");
        await _nowPlaying.PlayNowAsync(tracks, 0);
        _nowPlaying.Seek(TimeSpan.FromSeconds(2));
        _recorder.WaitFor(s => s.Position == TimeSpan.FromSeconds(2));

        _nowPlaying.Stop();
        var stopped = _recorder.WaitFor(s => s.State == PlayerState.Stopped);
        Assert.Equal("One", Title(stopped));
        Assert.Equal(TimeSpan.Zero, stopped.Position);
        Assert.True(stopped.HasPlayableEntry);

        _recorder.Clear();
        _nowPlaying.Play();
        Assert.Equal(TimeSpan.Zero, _recorder.WaitFor(s => Plays(s, "One")).Position);

        _nowPlaying.TogglePlayPause();
        _recorder.WaitFor(s => s.State == PlayerState.Paused);
        _nowPlaying.Stop();
        _recorder.Clear();
        _nowPlaying.TogglePlayPause(); // straight after the stop
        _recorder.WaitFor(s => Plays(s, "One"));
    }

    [Fact]
    public async Task A_file_plays_as_the_only_entry_with_its_own_tags_and_is_not_added_to_the_library()
    {
        var tracks = await AddTracksAsync("One", "Two");
        await _nowPlaying.PlayNowAsync(tracks, 0);
        var path = TaggedMedia.Mp3(_folder, "outside.mp3", new TestTags(Title: "Outside", Artist: "Someone"));

        await _nowPlaying.PlayFileAsync(path);

        var now = _nowPlaying.Current;
        Assert.Equal(PlayerState.Playing, now.State);
        Assert.Equal(now.Playing!.Entry, Assert.Single(now.Entries));
        Assert.Null(now.Playing.Entry.Track);
        Assert.Equal(path, now.Playing.Entry.Path);
        Assert.Equal("Outside", Title(now));
        Assert.Equal("Someone", now.Playing.Fields[FieldCode.Artist].Text);
        Assert.Null(now.Next);
        Assert.Equal(2, (await _library.ReadTrackListAsync(new TrackListQuery([FieldCode.Title]), TestContext.Current.CancellationToken)).Count);
    }

    [Fact]
    public async Task A_file_that_cannot_play_is_the_playing_entry_with_its_error_until_another_plays()
    {
        await _nowPlaying.PlayFileAsync(Path.Combine(_folder, "missing.flac"));

        var failed = _nowPlaying.Current;
        Assert.Equal(PlayerState.Stopped, failed.State);
        Assert.Equal(AudioError.UnreadableFile, failed.LastError!.Error);
        Assert.False(failed.HasPlayableEntry);

        await _nowPlaying.PlayNowAsync(await AddTracksAsync("One"), 0);
        Assert.Null(_nowPlaying.Current.LastError);
        Assert.Equal(PlayerState.Playing, _nowPlaying.Current.State);
    }

    [Fact]
    public async Task Tracks_the_library_no_longer_has_are_left_out_and_a_chosen_one_changes_nothing()
    {
        var tracks = await AddTracksAsync("One", "Two");
        var gone = new TrackId(long.MaxValue);

        await _nowPlaying.PlayNowAsync([gone, tracks[0], tracks[1]], 2);
        Assert.Equal(tracks, _nowPlaying.Current.Entries.Select(entry => entry.Track!.Value));
        Assert.Equal("Two", Title(_nowPlaying.Current));

        await _nowPlaying.PlayNowAsync([gone, tracks[0]], 0);
        Assert.Equal(2, _nowPlaying.Current.Entries.Count);
        Assert.Equal("Two", Title(_nowPlaying.Current));
    }

    /// <summary>Deletes a Track's file, so its <b>Entry</b> cannot play. Before what comes before it plays: these Tracks are so short that the next one is opened at once.</summary>
    private void Lose(string title) => File.Delete(Path.Combine(_music, title + ".mp3"));

    /// <summary>Replaces a Track's file with bytes no decoder takes: it is there, but fails to open.</summary>
    private void Spoil(string title) => File.WriteAllText(Path.Combine(_music, title + ".mp3"), "not audio");

    [Fact]
    public async Task Next_passes_over_entries_that_are_missing_or_fail_to_open_and_says_so_until_the_next_start()
    {
        var tracks = await AddTracksAsync("One", "Two", "Three", "Four", "Five");
        Lose("Two");
        Spoil("Three");
        await _nowPlaying.PlayNowAsync(tracks, 0);

        _nowPlaying.Next();

        var now = _recorder.WaitFor(s => Plays(s, "Four"));
        Assert.Null(now.LastError);
        Assert.Equal("Three.mp3", Path.GetFileName(now.PassedOver!.Path));
        Assert.Equal(now.Entries[3], now.Playing!.Entry);

        _nowPlaying.Next();
        Assert.Null(_recorder.WaitFor(s => Plays(s, "Five")).PassedOver);
        Assert.Equal(["One", "Four", "Five"], Started());
    }

    [Fact]
    public async Task An_entry_on_a_drive_that_is_not_accessible_is_passed_over()
    {
        var root = OperatingSystem.IsWindows()
            ? Enumerable.Range('D', 'Z' - 'D' + 1).Select(letter => $"{(char)letter}:\\").Last(drive => !Directory.Exists(drive))
            : "/no-such-volume/";
        await _nowPlaying.PlayFileAsync(Path.Combine(root, "music", "song.mp3"));

        Assert.Equal(PlayerState.Stopped, _nowPlaying.Current.State);
        Assert.Equal(AudioError.UnreadableFile, _nowPlaying.Current.LastError!.Error);
    }

    [Fact]
    public async Task When_a_track_ends_entries_that_cannot_play_are_passed_over()
    {
        var tracks = await AddTracksAsync("One", "Two", "Three");
        Lose("Two");
        await _nowPlaying.PlayNowAsync(tracks, 0);

        PlayOut(_nowPlaying, () => _nowPlaying.Current.State == PlayerState.Stopped, "the list has played");

        Assert.Equal(["One", "Three"], Started());
    }

    [Fact]
    public async Task Play_now_on_an_entry_that_cannot_play_starts_the_first_after_it_that_can()
    {
        var tracks = await AddTracksAsync("One", "Two", "Three");
        Spoil("Two");

        await _nowPlaying.PlayNowAsync(tracks, 1);

        Assert.True(Plays(_nowPlaying.Current, "Three"));
        Assert.Equal("Two.mp3", Path.GetFileName(_nowPlaying.Current.PassedOver!.Path));
        Assert.Equal(3, _nowPlaying.Current.Entries.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Next_with_nothing_playable_left_stops_once_and_play_starts_the_same_entry_again(bool missing)
    {
        var tracks = await AddTracksAsync("One", "Two", "Three");
        foreach (var title in new[] { "Two", "Three" })
        {
            if (missing) Lose(title);
            else Spoil(title);
        }

        await _nowPlaying.PlayNowAsync(tracks, 0);

        _nowPlaying.Next();

        var stopped = _recorder.WaitFor(s => s.State == PlayerState.Stopped);
        Assert.Equal("One", Title(stopped));
        Assert.Equal("Three.mp3", Path.GetFileName(stopped.PassedOver!.Path));
        Assert.True(stopped.HasPlayableEntry);
        _recorder.Clear();
        _nowPlaying.Play();
        Assert.Null(_recorder.WaitFor(s => Plays(s, "One")).PassedOver);
        Assert.DoesNotContain(_recorder.Seen, seen => seen.Snapshot.State == PlayerState.Stopped);
        Assert.Equal(PlayerState.Playing, _player.Current.State);
    }

    [Fact]
    public async Task A_list_with_nothing_playable_stops_at_the_chosen_entry_with_its_error()
    {
        var tracks = await AddTracksAsync("One", "Two", "Three");
        Lose("Two");
        Spoil("Three");
        await _nowPlaying.PlayNowAsync(tracks, 0);

        await _nowPlaying.PlayNowAsync(tracks, 1);

        var now = _nowPlaying.Current;
        Assert.Equal(PlayerState.Stopped, now.State);
        Assert.Equal(now.Entries[1], now.Playing!.Entry);
        Assert.Equal("Two.mp3", Path.GetFileName(now.LastError!.Path));
        Assert.Equal("Three.mp3", Path.GetFileName(now.PassedOver!.Path));
        Assert.False(now.HasPlayableEntry);
        _nowPlaying.Dispose(); // runs what is queued: the player's own stop changes nothing
        Assert.NotNull(_nowPlaying.Current.LastError);
    }

    [Fact]
    public async Task Skips_do_not_wait_for_the_fade_and_only_the_last_one_is_heard()
    {
        await PlayAtAsync(await AddLongTracksAsync("One", "Two", "Three"), 0, 5);

        _nowPlaying.Next();
        _nowPlaying.Next();
        _recorder.WaitFor(s => Plays(s, "Three")); // while nothing takes what plays

        var period = new float[4800 * 2];
        Assert.Equal(240, _capture.Drain(period)); // the rest of One, which the seek has cut
        // Only a little of Three: taken as fast as it decodes, it can be over before its position is published.
        Assert.True(SpinWait.SpinUntil(() => _capture.Drain(period) > 0, TimeSpan.FromSeconds(10)), $"nothing follows One: {_nowPlaying.Current.State}");
        _recorder.WaitFor(s => Plays(s, "Three") && s.Position > TimeSpan.Zero);
        Assert.Equal(["Two", "Three"], Started());
        Assert.All(_recorder.Seen.Where(s => Plays(s.Snapshot, "Two")), s => Assert.Equal(TimeSpan.Zero, s.Snapshot.Position));
    }

    [Fact]
    public async Task A_file_that_breaks_while_it_plays_is_passed_over_but_a_failed_output_stops()
    {
        var tracks = await AddTracksAsync("One", "Two");
        using var engine = new BreakingEngine(_engine);
        using var player = new Player(engine, NullLogger<Player>.Instance);
        using var nowPlaying = new NowPlaying(player, _library, NullLogger<NowPlaying>.Instance);
        using var recorder = new NowPlayingRecorder(nowPlaying);
        await nowPlaying.PlayNowAsync(tracks, 0);

        engine.Break(AudioError.CorruptFile);
        var second = recorder.WaitFor(s => Plays(s, "Two"));
        Assert.Equal("One.mp3", Path.GetFileName(second.PassedOver!.Path));

        nowPlaying.SetSmoothFades(false);
        await nowPlaying.PlayNowAsync(tracks, 0);
        Assert.Equal(240, _capture.Drain(new float[240 * 2])); // Two, going silent
        Assert.True(SpinWait.SpinUntil(() => _capture.Drain(new float[240 * 2]) > 0, TimeSpan.FromSeconds(10)), "One did not start");
        recorder.Clear();
        engine.BreakUntil(AudioError.OutputFailed, () => nowPlaying.Current.State == PlayerState.Stopped); // it is opened once more first
        var lost = recorder.WaitFor(s => s.State == PlayerState.Stopped);
        Assert.Equal("One", Title(lost));
        Assert.Equal(AudioError.OutputFailed, lost.LastError!.Error);
        Assert.Null(lost.PassedOver);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_file_that_breaks_after_a_pause_stays_paused_and_play_goes_on_past_it(bool onceSilent)
    {
        var tracks = await AddTracksAsync("One", "Two");
        var logger = new ListLogger<Player>();
        using var engine = new BreakingEngine(_engine);
        using var player = new Player(engine, logger);
        using var nowPlaying = new NowPlaying(player, _library, NullLogger<NowPlaying>.Instance);
        using var recorder = new NowPlayingRecorder(nowPlaying);
        await nowPlaying.PlayNowAsync(tracks, 0);
        nowPlaying.Pause();
        recorder.WaitFor(s => s.State == PlayerState.Paused);
        if (onceSilent)
        {
            _capture.PlayFadeOut();
            recorder.WaitFor(s => s.State == PlayerState.Paused && s.Position > TimeSpan.Zero);
        }

        engine.Break(AudioError.CorruptFile);
        Assert.True(SpinWait.SpinUntil(() => logger.Entries.Any(entry => entry.Message.Contains("One.mp3 failed", StringComparison.Ordinal)), TimeSpan.FromSeconds(10)));
        await nowPlaying.QueueNextAsync([]); // after what the failure led to
        Assert.Equal((PlayerState.Paused, "One"), (nowPlaying.Current.State, Title(nowPlaying.Current)));
        Assert.Null(nowPlaying.Current.LastError);

        nowPlaying.Play();

        Assert.Equal("One.mp3", Path.GetFileName(recorder.WaitFor(s => Plays(s, "Two")).PassedOver!.Path));
    }

    [Fact]
    public async Task Without_an_output_device_the_first_entry_stops_with_the_error_and_none_is_passed_over()
    {
        var tracks = await AddTracksAsync("One", "Two");
        using var output = new NoDeviceOutput();
        using var engine = new AudioEngine(output, NullLogger<AudioEngine>.Instance);
        using var player = new Player(engine, NullLogger<Player>.Instance);
        using var nowPlaying = new NowPlaying(player, _library, NullLogger<NowPlaying>.Instance);

        await nowPlaying.PlayNowAsync(tracks, 0);

        Assert.Equal("One", Title(nowPlaying.Current));
        Assert.Equal(AudioError.NoOutputDevice, nowPlaying.Current.LastError!.Error);
        Assert.Null(nowPlaying.Current.PassedOver);
    }

    /// <summary>Adds a 30 s WAV per title to the Library and returns the Tracks in that order.</summary>
    private async Task<IReadOnlyList<TrackId>> AddLongTracksAsync(params string[] titles)
    {
        for (var i = 0; i < titles.Length; i++)
        {
            var number = (uint)(i + 1);
            TaggedMedia.Edit(TestMedia.WriteToneWav(_music, titles[i] + ".wav", 8000, 30 * 8000), file =>
            {
                file.Tag.Title = titles[i];
                file.Tag.Track = number;
            });
        }

        return await ScanAsync();
    }

    private async Task PlayAtAsync(IReadOnlyList<TrackId> tracks, int start, double seconds)
    {
        await _nowPlaying.PlayNowAsync(tracks, start);
        _recorder.Clear();
        _nowPlaying.Seek(TimeSpan.FromSeconds(seconds));
        _recorder.WaitFor(s => s.Position == TimeSpan.FromSeconds(seconds));
        _recorder.Clear();
    }

    [Theory]
    [InlineData(25, "Two")]
    [InlineData(20, "One")] // more than 20 s, not 20 s
    [InlineData(10, "One")]
    public async Task Previous_restarts_a_track_that_has_played_more_than_20_s_and_else_goes_back(double position, string expected)
    {
        var tracks = await AddLongTracksAsync("One", "Two");
        await PlayAtAsync(tracks, 1, position);

        _nowPlaying.Previous();

        Assert.Equal(TimeSpan.Zero, _recorder.WaitFor(s => Plays(s, expected) && s.Position == TimeSpan.Zero).Position);
        Assert.Equal([expected], Started());
    }

    [Fact]
    public async Task Previous_goes_back_from_any_position_while_paused_or_stopped_and_plays()
    {
        var tracks = await AddLongTracksAsync("One", "Two", "Three");
        await PlayAtAsync(tracks, 2, 25);
        _nowPlaying.Pause();
        _recorder.WaitFor(s => s.State == PlayerState.Paused);

        _nowPlaying.Previous();
        _recorder.WaitFor(s => Plays(s, "Two"));

        _nowPlaying.Stop();
        _recorder.WaitFor(s => s.State == PlayerState.Stopped);
        _nowPlaying.Previous();
        _recorder.WaitFor(s => Plays(s, "One"));
    }

    [Fact]
    public async Task Previous_at_the_first_entry_does_nothing()
    {
        var tracks = await AddLongTracksAsync("One", "Two");
        await PlayAtAsync(tracks, 0, 10);

        _nowPlaying.Previous();
        _nowPlaying.Dispose(); // runs what is queued

        Assert.Equal("One", Title(_nowPlaying.Current));
        Assert.Equal(PlayerState.Playing, _nowPlaying.Current.State);
        Assert.True(_nowPlaying.Current.Position >= TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Previous_passes_over_entries_that_cannot_play_to_the_nearest_earlier_one_that_can()
    {
        var tracks = await AddTracksAsync("One", "Two", "Three", "Four");
        Lose("Two");
        Spoil("Three");
        await _nowPlaying.PlayNowAsync(tracks, 3);

        _nowPlaying.Previous();

        Assert.Equal("Two.mp3", Path.GetFileName(_recorder.WaitFor(s => Plays(s, "One")).PassedOver!.Path));
    }

    /// <summary>
    /// Adds a Track per name, which gives its title and its album: "A1" is the first of album A;
    /// a name without a letter first has no album. Returns the Tracks by name.
    /// </summary>
    private async Task<Dictionary<string, TrackId>> AddAlbumsAsync(params string[] names)
    {
        foreach (var name in names)
        {
            TaggedMedia.Mp3(_music, name + ".mp3", new TestTags(
                Title: name, Artist: "Artist", Album: char.IsLetter(name[0]) ? name[..1] : null, TrackNo: uint.Parse(name[^1..], System.Globalization.CultureInfo.InvariantCulture)));
        }

        var tracks = await ScanAsync();
        var fields = await _library.ReadFieldsAsync(tracks, [FieldCode.Title], TestContext.Current.CancellationToken);
        return tracks.ToDictionary(track => fields[track][FieldCode.Title].Text!);
    }

    private async Task PlayListAsync(Dictionary<string, TrackId> tracks, IReadOnlyList<string> list, int start)
    {
        await _nowPlaying.PlayNowAsync([.. list.Select(name => tracks[name])], start);
        _recorder.Clear();
    }

    /// <summary>Runs <paramref name="command"/> and gives the titles it started.</summary>
    private string[] StartedBy(Action command)
    {
        command();
        _nowPlaying.Dispose(); // runs what is queued
        return Started();
    }

    [Fact]
    public async Task Next_album_starts_the_first_upcoming_entry_of_another_album()
    {
        var tracks = await AddAlbumsAsync("A1", "A2", "B1", "B2", "11");
        await PlayListAsync(tracks, ["A1", "A2", "11", "B1", "B2"], 0);

        Assert.Equal(["B1"], StartedBy(_nowPlaying.NextAlbum)); // an Entry without an album is passed over
    }

    [Fact]
    public async Task Next_album_without_another_album_does_nothing()
    {
        var tracks = await AddAlbumsAsync("A1", "A2", "B1");
        await PlayListAsync(tracks, ["B1", "A1", "A2"], 1);

        Assert.Empty(StartedBy(_nowPlaying.NextAlbum));
        Assert.Equal(PlayerState.Playing, _nowPlaying.Current.State);
        Assert.Equal("A1", Title(_nowPlaying.Current));
    }

    [Fact]
    public async Task Album_jumps_know_the_albums_of_tracks_that_left_the_library()
    {
        var tracks = await AddAlbumsAsync("A1", "A2", "B1");
        await PlayListAsync(tracks, ["A1", "A2", "B1"], 0);
        DeleteFromLibrary(tracks.Values);

        _nowPlaying.NextAlbum();
        _recorder.WaitFor(s => Plays(s, "B1"));

        Assert.Equal(["B1", "A1"], StartedBy(_nowPlaying.PreviousAlbum));
    }

    [Theory]
    [InlineData(127, true)]
    [InlineData(128, false)]
    public async Task Next_album_looks_at_128_upcoming_entries(int sameAlbum, bool found)
    {
        var tracks = await AddAlbumsAsync("A1", "A2", "B1");
        await PlayListAsync(tracks, ["A1", .. Enumerable.Repeat("A2", sameAlbum), "B1"], 0);

        Assert.Equal(found ? ["B1"] : [], StartedBy(_nowPlaying.NextAlbum));
    }

    [Fact]
    public async Task Previous_album_starts_the_first_entry_of_the_album_before()
    {
        var tracks = await AddAlbumsAsync("A1", "A2", "A3", "B1", "B2");
        await PlayListAsync(tracks, ["A1", "A2", "A3", "B1", "B2"], 4);

        Assert.Equal(["A1"], StartedBy(_nowPlaying.PreviousAlbum));
    }

    [Fact]
    public async Task Previous_album_starts_that_albums_first_entry_even_when_another_album_is_between()
    {
        var tracks = await AddAlbumsAsync("A1", "A2", "B1", "C1");
        await PlayListAsync(tracks, ["B1", "A1", "C1", "A2", "C1"], 4);

        Assert.Equal(["A1"], StartedBy(_nowPlaying.PreviousAlbum));
    }

    [Fact]
    public async Task Previous_album_does_nothing_in_the_first_album()
    {
        var tracks = await AddAlbumsAsync("A1", "A2", "B1");
        await PlayListAsync(tracks, ["A1", "A2", "B1"], 1);

        Assert.Empty(StartedBy(_nowPlaying.PreviousAlbum));
    }

    [Theory]
    [InlineData(249, true)]
    [InlineData(250, false)]
    public async Task Previous_album_looks_at_250_earlier_entries(int sameAlbum, bool found)
    {
        var tracks = await AddAlbumsAsync("A1", "A2", "B1");
        await PlayListAsync(tracks, ["A1", "A2", .. Enumerable.Repeat("B1", sameAlbum + 1)], sameAlbum + 2);

        Assert.Equal(found ? ["A1"] : [], StartedBy(_nowPlaying.PreviousAlbum));
    }

    [Fact]
    public async Task Albums_of_the_same_name_by_different_album_artists_are_different_albums()
    {
        foreach (var artist in new[] { "First", "Second" })
        {
            TaggedMedia.Mp3(_music, artist + ".mp3", new TestTags(Title: artist, Artist: "Guest", Album: "Hits", AlbumArtist: artist));
        }

        await _nowPlaying.PlayNowAsync(await ScanAsync(), 0);
        var other = Title(_nowPlaying.Current) == "First" ? "Second" : "First";
        _recorder.Clear();

        Assert.Equal([other], StartedBy(_nowPlaying.NextAlbum));
    }

    [Fact]
    public async Task Next_album_passes_over_its_entries_that_cannot_play()
    {
        var tracks = await AddAlbumsAsync("A1", "B1", "B2");
        Lose("B1");
        await PlayListAsync(tracks, ["A1", "B1", "B2"], 0);

        Assert.Equal(["B2"], StartedBy(_nowPlaying.NextAlbum));
    }

    [Fact]
    public async Task Play_random_fills_the_list_with_the_tracks_in_order_and_starts_one_the_random_numbers_pick()
    {
        var tracks = await AddTracksAsync("One", "Two", "Three", "Four", "Five");

        async Task<List<string>> PicksAsync(int seed)
        {
            using var nowPlaying = new NowPlaying(_player, _library, NullLogger<NowPlaying>.Instance, new Random(seed));
            var picks = new List<string>();
            for (var i = 0; i < 30; i++)
            {
                await nowPlaying.PlayRandomAsync(tracks);
                Assert.Equal(PlayerState.Playing, nowPlaying.Current.State);
                Assert.Equal(tracks, nowPlaying.Current.Entries.Select(entry => entry.Track!.Value));
                picks.Add(Title(nowPlaying.Current)!);
            }

            return picks;
        }

        var picks = await PicksAsync(1);
        Assert.Equal(5, picks.Distinct().Count());
        Assert.All(picks.Zip(picks.Skip(1)), pair => Assert.NotEqual(pair.First, pair.Second)); // always a jump
        Assert.Equal(picks, await PicksAsync(1));
        Assert.NotEqual(picks, await PicksAsync(2));
    }

    [Fact]
    public async Task Play_random_picks_again_until_a_track_can_play()
    {
        var tracks = await AddTracksAsync("One", "Two", "Three", "Four", "Five");
        foreach (var title in new[] { "Two", "Three", "Four", "Five" }) Lose(title);

        await _nowPlaying.PlayRandomAsync(tracks);

        Assert.True(Plays(_nowPlaying.Current, "One"));
    }

    [Fact]
    public async Task Play_random_without_tracks_changes_nothing()
    {
        await _nowPlaying.PlayNowAsync(await AddTracksAsync("One"), 0);

        await _nowPlaying.PlayRandomAsync([]);
        await _nowPlaying.PlayRandomAsync([new TrackId(long.MaxValue)]);

        Assert.True(Plays(_nowPlaying.Current, "One"));
        Assert.Single(_nowPlaying.Current.Entries);
    }
}
