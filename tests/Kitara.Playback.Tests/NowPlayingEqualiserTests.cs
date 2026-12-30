using System.Reflection;
using Kitara.Audio;
using Kitara.Audio.Tests;
using Kitara.Fields;
using Kitara.Library;
using Kitara.Settings.Tests;
using Kitara.Tags.Tests;
using Microsoft.Extensions.Logging;

namespace Kitara.Playback.Tests;

/// <summary>
/// Which curve each <b>Track</b> has: its own <b>Equaliser preset</b>, the one of its genre, or the user's choice. The curves here are only
/// gains and the Tracks hold one constant level, so every sample heard tells which curve acted on it.
/// </summary>
public sealed class NowPlayingEqualiserTests : NowPlayingTestBase
{
    private const int Rate = 48000;
    private const int Glide = Rate / 200; // within which one curve follows another
    private const float Level = 0.5f;

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    private static EqualiserCurve Gain(double gain) => new(20 * Math.Log10(gain), new double[10]);

    private static readonly EqualiserCurve User = Gain(0.8);

    /// <summary>The presets, whose names say what they leave of the level.</summary>
    private static readonly EqualiserPreset[] Presets = [new("Half", Gain(0.5)), new("Quarter", Gain(0.25)), new("Fifth", Gain(0.2))];

    private static readonly EqualiserChoice Chosen = new(User, Presets);
    private static readonly EqualiserChoice ByGenre = new(null, Presets);

    private readonly ListLogger<NowPlaying> _log = new();

    /// <summary>Adds Tracks to the Library, each <paramref name="seconds"/> long.</summary>
    /// <param name="tracks">A title for each, and after it maybe <c>=</c> with its own preset, and <c>:</c> with its genres.</param>
    private async Task<TrackId[]> AddAsync(double seconds, params string[] tracks)
    {
        var titles = new List<string>();
        var own = new Dictionary<string, string>();
        foreach (var track in tracks)
        {
            var genres = track.Split(':');
            var preset = genres[0].Split('=');
            titles.Add(preset[0]);
            if (preset.Length > 1) own[preset[0]] = preset[1];
            Write(preset[0], seconds, genres.Length > 1 ? genres[1].Split('/') : []);
        }

        await ScanAsync();
        foreach (var (title, preset) in own) SetField(FieldCode.EqualiserName, $"'{preset}'", title);
        return [.. titles.Select(title => _tracks[title])];
    }

    private void Write(string title, double seconds, params string[] genres) =>
        TaggedMedia.Edit(TestMedia.WriteWav(_music, title + ".wav", Rate, (int)(seconds * Rate), _ => (16384, 16384)), file =>
        {
            file.Tag.Title = title;
            file.Tag.Genres = genres;
        });

    private NowPlaying Start(EqualiserChoice? choice, IPlayer? player = null, ILibrary? library = null, StartUpMode startUp = StartUpMode.DoNothing) =>
        new(player ?? _player, library ?? _library, _log, new Random(1), startUp, equaliser: choice);

    private float[] Take(int frames)
    {
        var (taken, got) = (new float[frames * 2], 0);
        _capture.PlayOut(() => got == frames, $"{frames} frames are heard", take: () =>
        {
            var more = _capture.Drain(taken.AsSpan(got * 2));
            got += more;
            return more;
        });
        return taken;
    }

    /// <summary>Hears so many frames, all with this gain.</summary>
    private void Hear(int frames, double gain, string what)
    {
        var heard = Take(frames);
        for (var i = 0; i < heard.Length; i++)
            Assert.True(Math.Abs(heard[i] - (Level * gain)) < 1e-4, $"{what}: {heard[i] / Level:0.###} of the level at frame {i / 2} of {frames}, not {gain}");
    }

    private void HearGlide() => Take(Glide);

    private static void WaitUntil(Func<bool> condition, string what) => Assert.True(SpinWait.SpinUntil(condition, Limit), $"timed out waiting until {what}");

    private static string? TitleOf(NowPlaying nowPlaying) => nowPlaying.Current.Playing?.Fields[FieldCode.Title].Text;

    /// <summary>Has the Library say that something in it changed, as it does for every change that Kitara makes.</summary>
    private void SayChanged()
    {
        Write("New" + Guid.NewGuid().ToString("N"), 1);
        _library.ScanAsync([_music], TestContext.Current.CancellationToken).Wait();
    }

    private void Retag(FieldCode field, string? value, string title)
    {
        SetField(field, value is null ? null : $"'{value}'", title);
        SayChanged();
    }

    // ------------------------------------------------------------------ the rule

    [Theory]
    [InlineData("T", false, 0.8)]
    [InlineData("T=Half", false, 0.5)]
    [InlineData("T=No such preset", false, 1)]
    [InlineData("T=half", false, 1)] // names match exactly
    [InlineData("T:Quarter", false, 0.8)]
    [InlineData("T:Quarter", true, 0.25)]
    [InlineData("T=Half:Quarter", true, 0.5)]
    [InlineData("T=No such preset:Quarter", true, 1)]
    [InlineData("T:Bebop", true, 1)]
    [InlineData("T", true, 1)]
    [InlineData("T:Bebop/Quarter/Half", true, 0.25)] // the first that has one
    public async Task A_track_has_its_own_preset_or_that_of_its_genre_or_the_users_choice(string track, bool isByGenre, double gain)
    {
        var tracks = await AddAsync(1, track);
        using var nowPlaying = Start(isByGenre ? ByGenre : Chosen);
        await nowPlaying.PlayNowAsync(tracks, 0);

        Hear(Rate / 2, gain, "from the first sample");

        nowPlaying.SetEqualiser(null);
        HearGlide();
        Hear(Rate / 4, 1, "off");
    }

    [Fact]
    public async Task A_file_outside_the_library_goes_by_the_genre_in_its_tags()
    {
        Write("Outside", 1, "Half");
        using var nowPlaying = Start(ByGenre);
        await nowPlaying.PlayFileAsync(Path.Combine(_music, "Outside.wav"));

        Hear(Rate / 2, 0.5, "its genre's");
        nowPlaying.SetEqualiser(Chosen);
        HearGlide();
        Hear(Rate / 4, 0.8, "the user's choice");
    }

    [Fact]
    public void A_name_is_found_however_its_letters_are_written()
    {
        var choice = new EqualiserChoice(null, [new("Caf\u00e9", User)]);
        Assert.Equal(User, choice.CurveFor(new TrackEqualiser(null, ["Cafe\u0301"])));
        Assert.True(choice.Has("Cafe\u0301"));
        Assert.Equal(EqualiserCurve.Flat, choice.CurveFor(null));
    }

    // ------------------------------------------------------------------ from Track to Track

    [Fact]
    public async Task Each_track_has_its_own_curve_exactly_from_the_join_on()
    {
        const int Length = (2 * Rate) + 11;
        var tracks = await AddAsync(Length / (double)Rate, "A=Half", "B", "C=Quarter", "D=Fifth");
        using var nowPlaying = Start(Chosen);
        await nowPlaying.PlayNowAsync(tracks, 0);
        nowPlaying.Settle(_player);

        Hear(Length, 0.5, "A");
        foreach (var (title, gain) in new[] { ("B", 0.8), ("C", 0.25), ("D", 0.2) })
        {
            HearGlide();
            Hear(Length - Glide, gain, title);
        }
    }

    [Fact]
    public async Task In_a_crossfade_each_track_keeps_its_own()
    {
        var tracks = await AddAsync(6, "A=Half", "B=Quarter");
        using var nowPlaying = Start(Chosen);
        nowPlaying.SetCrossfade(OneSecond);
        await nowPlaying.PlayNowAsync(tracks, 0);
        Hear(Rate, 0.5, "A alone");

        nowPlaying.Next();
        nowPlaying.Settle(_player);
        WaitUntil(() => TitleOf(nowPlaying) == "B", "B is the playing Track");
        HearGlide(); // the ramp of the new one
        var heard = Take(Rate / 2);
        for (var i = 0; i < Rate / 2; i++)
        {
            var falling = 1 - ((Glide + i + 1) / (double)Rate);
            Assert.Equal(Level * ((0.5 * falling) + 0.25) / (falling + 1), heard[2 * i], 1e-4);
        }

        Take(Rate / 2);
        Hear(Rate / 2, 0.25, "B alone");
    }

    /// <summary>The Track that follows by itself, whose Fields were read to see whether it may overlap. A change counts for it although that was before.</summary>
    [Theory]
    [InlineData("Nothing", 0.5, 0.25)]
    [InlineData("Its preset is replaced", 1, 0.4)]
    [InlineData("It gets another preset", 0.5, 0.2)]
    [InlineData("By genre", 0.5, 0.25)]
    public async Task In_a_crossfade_at_the_end_each_track_keeps_its_own_also_after_a_late_change(string name, double playing, double following)
    {
        const int Length = 9 * Rate / 2;
        var tracks = await AddAsync(4.5, "A=Half", "B=Quarter:Fifth", "C");
        var engine = new WatchedEngine(_engine);
        using var player = new Player(engine, new ListLogger<Player>());
        using var nowPlaying = Start(Chosen, player);
        nowPlaying.SetCrossfade(OneSecond);
        await nowPlaying.PlayNowAsync(tracks, 0);
        nowPlaying.Settle(player);
        Hear(Rate, 0.5, "A before it");
        WaitUntil(() => GainOf(engine.Next) == 0.25, "B is prepared");

        // The same as without a crossfade, but that A has a preset of its own.
        LateChanges[name].Do(this, nowPlaying);
        nowPlaying.Settle(player);
        WaitUntil(() => GainOf(engine.Next) == following, "the change is known");
        nowPlaying.Settle(player);
        WaitUntil(() => engine.CanJoin, "B may start"); // a command keeps it from that, until a moment after it has run

        HearGlide();
        Hear(Length - (2 * Rate) - Glide, playing, "A alone");
        HearGlide(); // the ramp of B
        var heard = Take(Rate - Glide);
        for (var i = 0; i < Rate - Glide; i++)
        {
            var falling = 1 - ((Glide + i + 1) / (double)Rate);
            Assert.Equal(Level * ((playing * falling) + following) / (falling + 1), heard[2 * i], 1e-4);
        }

        Hear(Rate / 2, following, "B alone");
    }

    [Fact]
    public async Task The_same_file_as_a_track_of_the_library_has_the_tracks_preset()
    {
        var tracks = await AddAsync(3, "A");
        Write("B", 3);
        using var nowPlaying = Start(Chosen);
        nowPlaying.SetSmoothFades(false);
        await nowPlaying.PlayFileAsync(Path.Combine(_music, "B.wav"));
        nowPlaying.SetRepeat(RepeatMode.All);
        await nowPlaying.QueueLastAsync(tracks);
        await ScanAsync();
        SetField(FieldCode.EqualiserName, "'Quarter'", "B");
        nowPlaying.Next();
        nowPlaying.Settle(_player); // B, still as a file outside the Library, is ready to follow
        HearGlide(); // the cut
        Hear(Rate, 0.8, "A");

        await nowPlaying.QueueNextAsync([_tracks["B"]]);
        nowPlaying.Settle(_player);

        Hear(2 * Rate, 0.8, "A after it");
        HearGlide();
        Hear(Rate, 0.25, "B as a Track");
    }

    [Fact]
    public async Task A_skip_and_a_seek_near_the_end_keep_to_the_tracks_curves()
    {
        var tracks = await AddAsync(5, "A=Half", "B", "C=Quarter");
        using var nowPlaying = Start(Chosen);
        nowPlaying.SetSmoothFades(false);
        await nowPlaying.PlayNowAsync(tracks, 0);
        Hear(Rate / 2, 0.5, "A");
        nowPlaying.Next();
        nowPlaying.Settle(_player);
        HearGlide(); // the cut
        Hear(Rate / 2, 0.8, "B from its first sample");

        nowPlaying.Seek(TimeSpan.FromSeconds(4.5));
        nowPlaying.Settle(_player);
        Take(2 * Glide); // the cut and the rise
        Hear((Rate / 2) - Glide, 0.8, "B near its end");
        HearGlide();
        Hear(Rate / 2, 0.25, "C");
    }

    [Fact]
    public async Task On_an_output_opened_again_because_it_was_stuck_a_track_has_its_own()
    {
        var tracks = await AddAsync(5, "A=Half", "B=Quarter");
        var time = new FakeTime();
        using var player = new Player(_engine, new ListLogger<Player>(), time);
        using var nowPlaying = Start(Chosen, player);
        using var end = time.RunAtEnd(); // closing waits for a cut that nobody takes
        await nowPlaying.PlayNowAsync(tracks, 0);
        Hear(Rate / 2, 0.5, "A");
        nowPlaying.Next();
        nowPlaying.Settle(player);

        time.Advance(TimeSpan.FromSeconds(3)); // nothing takes what fades out
        nowPlaying.Settle(player);

        Hear(Rate / 2, 0.25, "B from its first sample");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_chosen_curve_takes_the_place_of_a_tracks_own_until_the_next_starts_also_when_it_repeats(bool repeats)
    {
        const int Length = 2 * Rate;
        var tracks = await AddAsync(2, "A=Half", "B=Half");
        using var nowPlaying = Start(Chosen);
        if (repeats) nowPlaying.SetRepeat(RepeatMode.One);
        await nowPlaying.PlayNowAsync(tracks, 0);
        nowPlaying.Settle(_player); // the next has its curve already
        Hear(Rate / 2, 0.5, "its own");

        nowPlaying.UseChosenCurve();
        HearGlide();
        Hear(Rate / 2, 0.8, "the user's");
        nowPlaying.SetEqualiser(Chosen with { Curve = Gain(0.6) });
        HearGlide();
        Hear(Length - Rate - (2 * Glide), 0.6, "the user's next one");
        HearGlide();
        Hear(Rate / 2, 0.5, "the next");
    }

    [Fact]
    public async Task In_the_player_a_file_that_followed_by_itself_keeps_its_equaliser_when_it_starts_again()
    {
        await AddAsync(2, "A", "B");
        await _player.OpenAsync(Path.Combine(_music, "A.wav"));
        Assert.Null(await _player.PrepareNextAsync(Path.Combine(_music, "B.wav"), equaliser: new FileEqualiser { Curve = Gain(0.5) }));
        Hear(2 * Rate, 1, "A");
        HearGlide();
        Hear(Rate / 2, 0.5, "B");

        _player.Stop();
        WaitUntil(() => _player.Current is { State: PlayerState.Stopped } now && now.Path!.EndsWith("B.wav", StringComparison.Ordinal), "it is stopped");
        HearUntilFaded();
        _player.Play();

        Hear(Rate / 2, 0.5, "B again");
    }

    // ------------------------------------------------------------------ late changes

    /// <summary>Changes while A plays and B is ready to follow it. A has no preset of its own and the genre Half, B the preset Quarter and the genre Fifth.</summary>
    /// <param name="Now">What A has after it.</param>
    /// <param name="Then">What follows A has.</param>
    private sealed record LateChange(Action<NowPlayingEqualiserTests, NowPlaying> Do, double Now, double Then);

    private static readonly Dictionary<string, LateChange> LateChanges = new()
    {
        ["Nothing"] = new((_, _) => { }, 0.8, 0.25),
        ["Another is queued"] = new((test, now) => now.QueueNextAsync([test._tracks["C"]]).Wait(), 0.8, 0.8),
        ["The one after it is all that follows"] = new((_, now) => now.Remove([now.Current.Entries[1].Id]), 0.8, 0.8),
        ["Repeat One"] = new((_, now) => now.SetRepeat(RepeatMode.One), 0.8, 0.8),
        ["Its preset is replaced"] = new((_, now) => now.SetEqualiser(Chosen with { Presets = [new("Quarter", Gain(0.4))] }), 0.8, 0.4),
        ["Its preset is deleted"] = new((_, now) => now.SetEqualiser(Chosen with { Presets = [] }), 0.8, 1),
        ["Off"] = new((_, now) => now.SetEqualiser(null), 1, 1),
        ["By genre"] = new((_, now) => now.SetEqualiser(ByGenre), 0.5, 0.25),
        ["Another curve"] = new((_, now) => { now.SetEqualiser(Chosen with { Curve = Gain(0.6) }); now.UseChosenCurve(); }, 0.6, 0.25),
        ["It gets another preset"] = new((test, _) => test.Retag(FieldCode.EqualiserName, "Fifth", "B"), 0.8, 0.2),
        ["It loses its preset"] = new((test, _) => test.Retag(FieldCode.EqualiserName, null, "B"), 0.8, 0.8),
        ["The playing one gets a preset"] = new((test, _) => test.Retag(FieldCode.EqualiserName, "Fifth", "A"), 0.2, 0.25),
        ["Its genre changes, and it is chosen by that"] = new(
            (test, now) =>
            {
                now.SetEqualiser(ByGenre);
                test.SetField(FieldCode.EqualiserName, null, "B");
                test.Retag(FieldCode.Genre, "Half", "B");
            },
            0.5, 0.5),
    };

    public static TheoryData<string, bool> AllLateChanges
    {
        get
        {
            var rows = new TheoryData<string, bool>();
            foreach (var name in LateChanges.Keys)
            {
                rows.Add(name, false);
                rows.Add(name, true);
            }

            return rows;
        }
    }

    [Theory]
    [MemberData(nameof(AllLateChanges))]
    public async Task A_change_after_the_next_track_was_prepared_counts_for_it_from_its_first_sample(string name, bool isPaused)
    {
        const int Length = 3 * Rate;
        var change = LateChanges[name];
        var tracks = await AddAsync(3, "A:Half", "B=Quarter:Fifth", "C");
        var engine = new WatchedEngine(_engine);
        using var player = new Player(engine, new ListLogger<Player>());
        using var nowPlaying = Start(Chosen, player);
        nowPlaying.SetSmoothFades(false);
        await nowPlaying.PlayNowAsync(tracks, 0);
        nowPlaying.Settle(player);
        Hear(Rate, 0.8, "A before it");
        var taken = Rate;
        if (isPaused)
        {
            nowPlaying.Pause();
            nowPlaying.Settle(player);
            taken += HearUntilFaded();
        }

        change.Do(this, nowPlaying);
        nowPlaying.Settle(player);
        WaitUntil(() => GainOf(nowPlaying.Current.Equaliser) == change.Now && GainOf(engine.Next) == change.Then, "the change is known");
        nowPlaying.Settle(player);
        if (isPaused)
        {
            nowPlaying.Play();
            nowPlaying.Settle(player);
            Take(Rate / 20); // it rises
            taken += Rate / 20;
        }

        HearGlide();
        Hear(Length - taken - Glide, change.Now, "A after it");
        HearGlide();
        Hear(Rate, change.Then, "what follows");
    }

    private int HearUntilFaded()
    {
        var buffer = new float[2];
        var frames = 0;
        _capture.PlayOut(() => _capture.IsFadedOut, "it is silent", take: () =>
        {
            var got = _capture.Drain(buffer);
            frames += got;
            return got;
        });
        return frames;
    }

    private static double GainOf(IFileEqualiser? equaliser) => equaliser?.Curve is { } curve ? Math.Round(Math.Pow(10, curve.PreAmp / 20), 6) : 1;

    /// <summary>Knows the equaliser of the file that was prepared last to follow.</summary>
    private sealed class WatchedEngine(IAudioEngine inner) : ForwardingEngine(inner)
    {
        public volatile IFileEqualiser? Next;

        /// <summary>The next file is ready, and starts by itself when it is time.</summary>
        public volatile bool CanJoin;

        public override Task<AudioOpenResult> PrepareNextAsync(string path, IFileEqualiser? equaliser)
        {
            CanJoin = false;
            Next = equaliser;
            return base.PrepareNextAsync(path, equaliser);
        }

        public override bool HoldJoin()
        {
            CanJoin = false;
            return base.HoldJoin();
        }

        public override void JoinPrepared(Crossfade? crossfade)
        {
            base.JoinPrepared(crossfade);
            CanJoin = true;
        }
    }

    [Fact]
    public async Task A_changed_field_is_followed_while_it_plays_and_a_preset_that_was_left_stays_left()
    {
        var tracks = await AddAsync(3, "A=Half", "B");
        using var player = new ScriptedPlayer();
        using var nowPlaying = Start(Chosen, player);
        await nowPlaying.PlayNowAsync(tracks, 0);
        Assert.Equal(("Half", false), (nowPlaying.PlayingEqualiser!.Preset, nowPlaying.PlayingEqualiser.IsPresetLeft));
        nowPlaying.UseChosenCurve();
        Assert.Equal((User, true), (player.Equaliser!.Curve, nowPlaying.PlayingEqualiser.IsPresetLeft)); // at once
        using var recorder = new NowPlayingRecorder(nowPlaying);

        Retag(FieldCode.Genre, "Quarter", "A");
        WaitUntil(() => nowPlaying.PlayingEqualiser.Genres is ["Quarter"], "the genre is known");
        Assert.True(nowPlaying.PlayingEqualiser.IsPresetLeft);
        recorder.WaitFor(_ => true);

        // Chosen by genre there is no curve of the user's to have instead.
        nowPlaying.SetEqualiser(ByGenre);
        Assert.Equal(Presets[0].Curve, player.Equaliser.Curve);
        nowPlaying.SetEqualiser(Chosen);

        // Another preset is a new wish.
        Retag(FieldCode.EqualiserName, "Fifth", "A");
        WaitUntil(() => nowPlaying.PlayingEqualiser.Preset == "Fifth", "the preset is known");
        Assert.Equal(Presets[2].Curve, player.Equaliser.Curve);

        nowPlaying.Stop();
        await nowPlaying.QueueLastAsync([]);
        await nowPlaying.QueueLastAsync([]);
        Assert.Null(nowPlaying.PlayingEqualiser);
    }

    [Fact]
    public async Task Play_after_a_stop_starts_a_track_with_its_own_preset_again()
    {
        var tracks = await AddAsync(3, "A=Half");
        using var player = new ScriptedPlayer();
        using var nowPlaying = Start(Chosen, player);
        await nowPlaying.PlayNowAsync(tracks, 0);
        nowPlaying.UseChosenCurve();
        nowPlaying.Stop();
        nowPlaying.Play();
        await nowPlaying.QueueLastAsync([]);

        Assert.Equal(PlayerState.Playing, nowPlaying.Current.State);
        Assert.Equal(Presets[0].Curve, player.Equaliser!.Curve);
    }

    [Fact]
    public async Task What_resumes_at_the_start_has_its_own_preset_from_the_first_sample()
    {
        var tracks = await AddAsync(4, "A=Half");
        using (var before = Start(Chosen))
        {
            before.SetSmoothFades(false);
            await before.PlayNowAsync(tracks, 0);
            Hear(Rate, 0.5, "before");
            before.Settle(_player);
            WaitUntil(() => before.Current.Position > TimeSpan.FromSeconds(0.9), "the position is known");
        }

        using var nowPlaying = Start(Chosen, startUp: StartUpMode.ResumePlayback);
        await nowPlaying.QueueLastAsync([]);
        nowPlaying.Settle(_player);

        // It fades in, and never above its own curve.
        var heard = Take(Rate / 2);
        Assert.InRange(heard.Max(), 0.01, (Level * 0.5) + 1e-4);
        Hear(Rate / 2, 0.5, "resumed");
        Assert.Equal("Half", nowPlaying.PlayingEqualiser!.Preset);
    }

    // ------------------------------------------------------------------ a Library that is slow or fails

    /// <summary>The Library, whose answers about the curve alone wait for <see cref="Answer"/>, or fail.</summary>
    public class SlowLibrary : DispatchProxy
    {
        private ILibrary _inner = null!;

        /// <summary>What a read of these Fields of these Tracks waits for, and fails with; null for nothing.</summary>
        public Func<IReadOnlyList<TrackId>, IReadOnlyList<FieldCode>, Task?>? Before { get; set; }

        /// <summary>The last answer that had to wait.</summary>
        public Task Late { get; private set; } = Task.CompletedTask;

        public static (ILibrary Library, SlowLibrary Control) Over(ILibrary inner)
        {
            var library = Create<ILibrary, SlowLibrary>();
            var control = (SlowLibrary)library;
            control._inner = inner;
            return (library, control);
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == nameof(ILibrary.ReadFieldsAsync) && args is [IReadOnlyList<TrackId> tracks, IReadOnlyList<FieldCode> fields, ..] && Before?.Invoke(tracks, fields) is { } before)
            {
                var late = LaterAsync(before, tracks, fields);
                Late = late;
                return late;
            }

            return targetMethod.Invoke(_inner, args);
        }

        private async Task<IReadOnlyDictionary<TrackId, FieldValues>> LaterAsync(Task before, IReadOnlyList<TrackId> tracks, IReadOnlyList<FieldCode> fields)
        {
            await before.ConfigureAwait(false);
            return await _inner.ReadFieldsAsync(tracks, fields).ConfigureAwait(false);
        }
    }

    private static Task Failed => Task.FromException(new IOException("It cannot be read."));

    private static readonly CrossfadeSettings OneSecond = new(TimeSpan.FromSeconds(1), TimeSpan.Zero, ExceptAlbums: false, WhenSkipping: true);

    /// <summary>Everything that asks for B's curve before the join fails, or only comes later; what is read about B once it plays has it.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task The_next_track_joins_also_when_its_curve_is_not_known_in_time_and_gets_it_later(bool fails, bool hasCrossfade)
    {
        const int Length = 9 * Rate / 2;
        var tracks = await AddAsync(4.5, "A=Half", "B=Quarter");
        var (library, control) = SlowLibrary.Over(_library);
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var isAsked = false;
        control.Before = (asked, fields) =>
        {
            if (!asked.Contains(tracks[1]) || !fields.Contains(FieldCode.EqualiserName)) return null;
            if (fields.SequenceEqual(TrackEqualiser.Fields)) Volatile.Write(ref isAsked, true);
            return fails && !fields.Contains(FieldCode.Title) ? Failed : answer.Task;
        };
        using var nowPlaying = Start(Chosen, library: library);
        if (hasCrossfade) nowPlaying.SetCrossfade(OneSecond);
        await nowPlaying.PlayNowAsync(tracks, 0);

        try
        {
            Hear(2 * Rate, 0.5, "A");
            WaitUntil(() => Volatile.Read(ref isAsked), "it is time to prepare B");
            nowPlaying.Settle(_player);
            Hear(Length - (2 * Rate), 0.5, "A to its end");
            HearGlide();
            Hear(Rate / 2, 0.8, "B, with the user's curve");
            Assert.Equal(fails, _log.Entries.Any(entry => entry.Level == LogLevel.Error));
        }
        finally
        {
            answer.SetResult(); // Now Playing waits for it, also to be disposed of
        }

        WaitUntil(() => nowPlaying.PlayingEqualiser?.Preset == "Quarter", "it is known");
        nowPlaying.Settle(_player); // the engine is told right after that
        HearGlide();
        Hear(Rate / 2, 0.25, "B, with its own");
        Assert.Equal("B", TitleOf(nowPlaying));
    }

    [Fact]
    public async Task With_a_crossfade_one_failed_read_does_not_take_the_next_tracks_preset()
    {
        var tracks = await AddAsync(4.5, "A=Half", "B=Quarter");
        var (library, control) = SlowLibrary.Over(_library);
        control.Before = (asked, _) =>
        {
            if (asked.Count != 2) return null;
            control.Before = null;
            return Failed;
        };
        using var nowPlaying = Start(Chosen, library: library);
        nowPlaying.SetCrossfade(OneSecond);
        await nowPlaying.PlayNowAsync(tracks, 0);
        nowPlaying.Settle(_player);
        Assert.Null(control.Before);

        Hear(9 * Rate / 2, 0.5, "A, which is not overlapped");
        HearGlide();
        Hear(Rate, 0.25, "B");
    }

    [Fact]
    public async Task A_failed_read_at_the_join_does_not_wipe_a_preset_that_is_known()
    {
        var tracks = await AddAsync(2, "A=Half", "B=Quarter");
        var (library, control) = SlowLibrary.Over(_library);
        control.Before = (asked, fields) => asked.Contains(tracks[1]) && fields.Contains(FieldCode.Title) ? Failed : null;
        using var nowPlaying = Start(Chosen, library: library);
        await nowPlaying.PlayNowAsync(tracks, 0);
        nowPlaying.Settle(_player);

        Hear(2 * Rate, 0.5, "A");
        HearGlide();
        nowPlaying.Settle(_player);
        Assert.Contains(_log.Entries, entry => entry.Level == LogLevel.Error);
        Assert.Equal(("Quarter", tracks[1]), (nowPlaying.PlayingEqualiser?.Preset, nowPlaying.Current.Playing?.Entry.Track));
        Hear(Rate, 0.25, "B");
    }

    [Fact]
    public async Task A_curve_chosen_before_the_librarys_answer_stays_after_it()
    {
        var tracks = await AddAsync(3, "A=Half", "B=Quarter");
        var (library, control) = SlowLibrary.Over(_library);
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        control.Before = (asked, fields) => !asked.Contains(tracks[1]) ? null : fields.Contains(FieldCode.Title) ? Failed : answer.Task;
        using var nowPlaying = Start(Chosen, library: library);
        await nowPlaying.PlayNowAsync(tracks, 0);
        nowPlaying.Settle(_player);
        Hear(3 * Rate, 0.5, "A");
        HearGlide();
        Hear(Rate / 2, 0.8, "B, with the user's curve");
        nowPlaying.Settle(_player);

        nowPlaying.SetEqualiser(Chosen with { Curve = Gain(0.6) });
        nowPlaying.UseChosenCurve();
        answer.SetResult();
        WaitUntil(() => nowPlaying.PlayingEqualiser?.Preset == "Quarter", "it is known");
        nowPlaying.Settle(_player);
        HearGlide();
        Hear(Rate / 2, 0.6, "B, with what the user chose");

        // Another preset is a new wish, as ever.
        control.Before = null;
        Retag(FieldCode.EqualiserName, "Fifth", "B");
        WaitUntil(() => nowPlaying.PlayingEqualiser?.Preset == "Fifth", "it is known");
        nowPlaying.Settle(_player);
        HearGlide();
        Hear(Rate / 2, 0.2, "B, with its new one");
    }

    [Fact]
    public async Task An_answer_that_comes_after_a_later_one_does_not_count()
    {
        var tracks = await AddAsync(3, "A=Half");
        var (library, control) = SlowLibrary.Over(_library);
        using var player = new ScriptedPlayer();
        using var nowPlaying = Start(Chosen, player, library);
        await nowPlaying.PlayNowAsync(tracks, 0);
        var late = new TaskCompletionSource();
        control.Before = (_, fields) => fields.SequenceEqual(TrackEqualiser.Fields) ? late.Task : null;
        SayChanged();
        await nowPlaying.QueueLastAsync([]);
        control.Before = null;
        Retag(FieldCode.EqualiserName, "Fifth", "A");
        WaitUntil(() => nowPlaying.PlayingEqualiser?.Preset == "Fifth", "the preset is known");

        SetField(FieldCode.EqualiserName, "'Quarter'", "A"); // what the late one reads
        late.SetResult();
        await control.Late;
        await nowPlaying.QueueLastAsync([]);

        Assert.Equal("Fifth", nowPlaying.PlayingEqualiser!.Preset);
    }
}
