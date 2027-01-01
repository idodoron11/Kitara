using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Audio.Tests;

/// <summary>Which device plays, and moving to another one: what is heard on both, from a capture output that acts as several devices.</summary>
public sealed class OutputDeviceTests : IDisposable
{
    private const double Limit = -60; // dBFS, on what the sound may differ from an unbroken tone

    /// <summary>The same with a join in it: a file starts on a whole frame, so with half of one more or less than where the tone would be.</summary>
    private const double JoinedLimit = -40;

    private readonly string _folder = TestMedia.TempFolder();
    private readonly CaptureAudioOutput _capture = new();
    private readonly ListenedOutput _output;
    private readonly AudioEngine _engine;
    private readonly List<float> _heard = [];
    private readonly CaptureDevice _speakers, _headphones;
    private int _joins, _ends;
    private int _movedAt = -1; // the frames heard when the last device opened

    public OutputDeviceTests()
    {
        _speakers = Device("speakers", 48000);
        _headphones = Device("headphones", 96000);
        _capture.Devices = [_speakers, _headphones];
        _output = new ListenedOutput(_capture);
        _engine = new AudioEngine(_output, NullLogger<AudioEngine>.Instance);
        _engine.Joined += (_, _) => Interlocked.Increment(ref _joins);
        _engine.Ended += (_, _) => Interlocked.Increment(ref _ends);
    }

    public void Dispose()
    {
        _engine.Dispose();
        _capture.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private CaptureDevice Device(string name, int rate, string? id = null) =>
        new(new AudioDevice(id ?? "id of " + name, name), rate, Opening: () => _movedAt = _heard.Count / 2);

    // ------------------------------------------------------------------ listening

    private int Drain(int frames = 480)
    {
        var buffer = new float[frames * 2];
        var got = _capture.Drain(buffer);
        _heard.AddRange(buffer.AsSpan(0, got * 2));
        return got;
    }

    private void Take(int frames)
    {
        var until = (_heard.Count / 2) + frames;
        TakeUntil(() => _heard.Count / 2 == until, "the frames are there", () => until - (_heard.Count / 2));
    }

    private void TakeUntil(Func<bool> condition, string what, Func<int>? most = null)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"timed out waiting until {what}");
            if (Drain(Math.Min(480, most?.Invoke() ?? 480)) == 0) Thread.Sleep(1);
        }
    }

    private void TakeToEnd() => TakeUntil(() => Volatile.Read(ref _ends) > 0, "it has ended");

    /// <summary>Moves to the device, and hears how the one before falls silent. Returns how many frames were heard on the one before.</summary>
    private int MoveTo(CaptureDevice? device, AudioError expected = AudioError.None)
    {
        _engine.OutputDevice = device?.Device;
        Assert.True(SpinWait.SpinUntil(() => _output.HasFrames(960), TimeSpan.FromSeconds(20)), "there is enough to fall silent with");
        _output.Listen = () => Drain(48);
        var error = _engine.ReopenOutput();
        _output.Listen = null;
        Assert.Equal(expected, error);
        return _movedAt;
    }

    private void Start(string path, IFileEqualiser? equaliser = null)
    {
        Assert.Equal(AudioError.None, _engine.Open(path, equaliser).Error);
        Assert.Equal(AudioError.None, _engine.Play());
    }

    private async Task FollowWithAsync(string path, Crossfade? crossfade = null)
    {
        Assert.Equal(AudioError.None, (await _engine.PrepareNextAsync(path)).Error);
        _engine.JoinPrepared(crossfade);
    }

    private const int FileRate = 44100;

    private string Tone(string name, int frames, long first = 0) =>
        EncodedMedia.Write(Path.Combine(_folder, name), "flac", "flac", FileRate, frames, first: first);

    /// <summary>What is heard from frame <paramref name="from"/> on, but for the first 5 ms, is the tone from <paramref name="start"/> on.</summary>
    private void AssertIsTone(int from, int to, TimeSpan start, int rate, double limit = Limit)
    {
        Assert.True(to - from > rate / 20, $"there are only {to - from} frames to compare");
        var peak = 0.0;
        for (var i = from + (rate / 200); i < to; i++)
        {
            var t = start.TotalSeconds + ((double)(i - from) / rate);
            peak = Math.Max(peak, Math.Abs(_heard[i * 2] - (0.4 * Math.Sin(2 * Math.PI * 440 * t))));
            peak = Math.Max(peak, Math.Abs(_heard[(i * 2) + 1] - (0.4 * Math.Sin(2 * Math.PI * 660 * t))));
        }

        Assert.InRange(20 * Math.Log10(peak), -200, limit);
    }

    /// <summary>The sample of the file that a time is in begins here.</summary>
    private static TimeSpan SampleAt(double seconds) => TimeSpan.FromSeconds(Math.Floor((seconds * FileRate) + 1e-6) / FileRate);

    private static int Steepest(IReadOnlyList<float> heard, int from, int to, float limit) =>
        Enumerable.Range(from + 1, to - from - 1).FirstOrDefault(i => Math.Abs(heard[i * 2] - heard[(i - 1) * 2]) > limit || Math.Abs(heard[(i * 2) + 1] - heard[(i * 2) - 1]) > limit, -1);

    // ------------------------------------------------------------------ moving

    [Theory]
    [InlineData(48000)]
    [InlineData(44100)]
    [InlineData(96000)]
    [InlineData(192000)]
    public void The_sound_goes_on_at_the_same_position_and_at_the_rate_of_the_other_device(int rate)
    {
        var other = Device("other", rate);
        _capture.Devices = [_speakers, other];
        Start(Tone("tone.flac", 3 * FileRate));
        Take(24000);

        var moved = MoveTo(other);

        Assert.Equal(other, _capture.OpenDevice);
        Assert.Equal(rate, _capture.Format.SampleRate);
        TakeToEnd();
        var left = 3 - (moved / 48000.0);
        Assert.InRange((_heard.Count / 2) - moved, (left * rate) - 1, (left * rate) + (rate / FileRate) + 2); // to the end, and no more
        AssertIsTone(0, moved - 240, TimeSpan.Zero, 48000);
        AssertIsTone(moved, _heard.Count / 2, SampleAt(moved / 48000.0), rate);
        // Neither the end of the one nor the start of the other is a click: the tone itself moves 0.4 * 2 pi * 660 / rate.
        Assert.Equal(-1, Steepest(_heard, 0, moved, (0.0346f + (0.4f / 240)) * 1.05f));
        Assert.Equal(0, _heard[(moved - 1) * 2], 1e-3);
        Assert.Equal(0, _heard[moved * 2], 3e-3);
    }

    [Fact]
    public void The_position_goes_on_from_where_the_device_was()
    {
        Start(Tone("tone.flac", 3 * FileRate));
        Take(24000);
        var isMoving = true;
        TimeSpan? jump = null;
        var watch = new Thread(() =>
        {
            for (var last = TimeSpan.Zero; Volatile.Read(ref isMoving);)
            {
                var now = _engine.Position;
                if (now < last - TimeSpan.FromMilliseconds(0.1)) jump ??= now - last;
                last = now;
            }
        });
        watch.Start();

        for (var i = 0; i < 5; i++)
        {
            var moved = MoveTo(i % 2 == 0 ? _headphones : _speakers);
            Assert.True(moved > 0);
        }

        Volatile.Write(ref isMoving, false);
        watch.Join();
        Assert.Null(jump);
    }

    [Fact]
    public void What_is_paused_stays_paused_and_goes_on_from_there()
    {
        Start(Tone("tone.flac", 2 * FileRate));
        Take(24000);
        _engine.Pause();

        var moved = MoveTo(_headphones);

        Assert.Equal(24000, moved);
        Assert.Equal(TimeSpan.FromSeconds(0.5), _engine.Position);
        Assert.Equal(0, Drain());
        Assert.Equal(AudioError.None, _engine.Play());
        TakeToEnd();
        Assert.InRange(_heard.Count / 2, 24000 + (3 * 48000) - 1, 24000 + (3 * 48000) + 2);
        AssertIsTone(24000, _heard.Count / 2, TimeSpan.FromSeconds(0.5), 96000);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_file_that_waits_to_follow_still_joins_without_a_gap(bool isInItsDeck)
    {
        const int Half = 66_444;
        Start(Tone("1.flac", Half));
        Assert.Equal(AudioError.None, (await _engine.PrepareNextAsync(Tone("2.flac", Half, first: Half))).Error);
        if (isInItsDeck) _engine.JoinPrepared(); // else it was loaded for the rate of before, and is still to be put there
        Take(24000);

        var moved = MoveTo(_headphones);
        Assert.False(_engine.HasJoined);
        _engine.JoinPrepared();
        TakeUntil(() => Volatile.Read(ref _joins) == 1, "it has joined");
        Assert.NotNull(_engine.FollowJoin());
        TakeToEnd();

        Assert.InRange((_heard.Count / 2) - moved, ((2.0 * Half / FileRate) - (moved / 48000.0)) * 96000 - 3, ((2.0 * Half / FileRate) - (moved / 48000.0)) * 96000 + 6);
        AssertIsTone(moved, _heard.Count / 2, SampleAt(moved / 48000.0), 96000, JoinedLimit);
    }

    [Fact]
    public async Task A_file_that_is_still_loading_starts_at_the_new_rate()
    {
        Start(Tone("1.flac", FileRate));
        var loading = _engine.PrepareNextAsync(Tone("2.flac", FileRate, first: FileRate));

        var moved = MoveTo(_headphones);

        Assert.Equal(AudioError.None, (await loading).Error);
        _engine.JoinPrepared();
        TakeUntil(() => Volatile.Read(ref _joins) == 1, "it has joined");
        _engine.FollowJoin();
        TakeToEnd();
        AssertIsTone(moved, _heard.Count / 2, SampleAt(moved / 48000.0), 96000, JoinedLimit);
    }

    public static TheoryData<string, string> JoinedFormatsAndMoments
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var format in new[] { "flac", "mp3", "m4a" })
                foreach (var moment in new[] { "in its deck", "loaded", "loading" })
                    data.Add(format, moment);
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(JoinedFormatsAndMoments))]
    public async Task A_join_after_a_move_is_heard_as_it_is_without_one(string format, string moment)
    {
        const int Half = 66_444;
        string Of(int part) => format switch
        {
            "mp3" => Path.Combine(AppContext.BaseDirectory, "Media", "Committed", $"split-{part}.mp3"), // with a LAME gapless tag
            "m4a" => EncodedMedia.Write(Path.Combine(_folder, $"{part}.m4a"), "ipod", "aac", FileRate, Half, bitRate: 256_000, first: (part - 1) * Half),
            _ => Tone($"{part}.flac", Half, first: (part - 1) * Half),
        };
        var (first, second) = (Of(1), Of(2));
        var other = Device("other", FileRate);
        _capture.Devices = [Device("one", FileRate), other]; // at the rate of the files, so each sample can be compared
        async Task<(float[] Heard, int Moved)> PlayAsync(bool moves)
        {
            _heard.Clear();
            (_joins, _ends) = (0, 0);
            _engine.OutputDevice = null;
            Start(first);
            Take(24000);
            var loading = _engine.PrepareNextAsync(second);
            if (moment != "loading") Assert.Equal(AudioError.None, (await loading).Error);
            if (moment == "in its deck") _engine.JoinPrepared();
            var moved = moves ? MoveTo(other) : 0;
            Assert.Equal(AudioError.None, (await loading).Error);
            _engine.JoinPrepared();
            Assert.True(SpinWait.SpinUntil(() => _output.LeftIn(1) >= 4410, TimeSpan.FromSeconds(20)), "the next is there");
            TakeUntil(() => Volatile.Read(ref _joins) == 1, "it has joined");
            Assert.NotNull(_engine.FollowJoin());
            TakeToEnd();
            return ([.. _heard], moved);
        }

        var (unbroken, _) = await PlayAsync(moves: false);
        var (heard, at) = await PlayAsync(moves: true);

        Assert.Equal(2 * Half, unbroken.Length / 2);
        Assert.Equal(unbroken.Length, heard.Length);
        for (var i = 0; i < heard.Length; i++)
        {
            if (i / 2 > at - 230 && i / 2 < at + 230) continue; // it falls silent and comes back
            if (Math.Abs(heard[i] - unbroken[i]) > 1e-4) Assert.Fail($"frame {i / 2} is {heard[i]}, not {unbroken[i]}; the device changed at {at}, and the next file starts at {Half}");
        }
    }

    /// <summary>The producer of the other deck is held up once, holding nothing, as by a read of a disk that does not answer: where it logs that this broke.</summary>
    private sealed class HeldUpInTheNext(IAudioOutput inner) : ListenedOutput(inner), ILogger<AudioEngine>
    {
        private int _writes;

        public ManualResetEventSlim IsHeld { get; } = new();

        public ManualResetEventSlim IsLetGo { get; } = new();

        public override int Write(ReadOnlySpan<float> interleavedFrames, int deck) =>
            deck == 1 && Interlocked.Increment(ref _writes) == 1 ? throw new IOException("a test") : base.Write(interleavedFrames, deck);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (exception is not IOException) return;
            IsHeld.Set();
            IsLetGo.Wait(TimeSpan.FromSeconds(60));
        }
    }

    [Fact]
    public async Task A_next_file_whose_disk_does_not_answer_holds_no_move_up()
    {
        var output = new HeldUpInTheNext(_capture);
        using var engine = new AudioEngine(output, output);
        var joins = 0;
        engine.Joined += (_, _) => Interlocked.Increment(ref joins);
        Assert.Equal(AudioError.None, engine.Open(Tone("1.flac", FileRate)).Error);
        Assert.Equal(AudioError.None, (await engine.PrepareNextAsync(Tone("2.flac", FileRate))).Error);
        engine.JoinPrepared();
        Assert.True(output.IsHeld.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken), "it is held up");

        var moving = Task.Run(() =>
        {
            foreach (var device in new[] { _headphones, _speakers, _headphones }) // again while the next still waits to be opened
            {
                engine.OutputDevice = device.Device;
                Assert.Equal(AudioError.None, engine.ReopenOutput());
            }
        }, TestContext.Current.CancellationToken);
        var isOver = await Task.WhenAny(moving, Task.Delay(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken)) == moving;
        output.IsLetGo.Set(); // also when it isn't, or the test would not end
        await moving;

        Assert.True(isOver, "the moves waited for the disk");
        engine.JoinPrepared();
        Assert.True(SpinWait.SpinUntil(() => output.LeftIn(1) >= 9600, TimeSpan.FromSeconds(20)), "the next is there");
        Assert.Equal(AudioError.None, engine.Play());
        TakeUntil(() => Volatile.Read(ref joins) == 1, "it has joined");
        Assert.NotNull(engine.FollowJoin());
        TakeUntil(() => engine.HasEnded, "it has ended");
        Assert.Equal(2 * 96000, _heard.Count / 2, tolerance: 4.0);
    }

    /// <summary>
    /// The output moves while the disk of the next file, a tone of 2 s, does not answer; that file is then to be heard at once, and before the disk
    /// answers the engine is asked for <paramref name="more"/>, which waits for it.
    /// </summary>
    private async Task<List<AudioFailedEventArgs>> PlayTheNextFromASlowDiskAsync(HeldUpInTheNext output, AudioEngine engine, Action more, Action? meanwhile = null)
    {
        var failures = new List<AudioFailedEventArgs>();
        engine.Failed += (_, e) =>
        {
            lock (failures) failures.Add(e);
        };
        Assert.Equal(AudioError.None, engine.Open(Tone("1.flac", FileRate)).Error);
        Assert.Equal(AudioError.None, (await engine.PrepareNextAsync(Tone("2.flac", 2 * FileRate))).Error);
        engine.JoinPrepared();
        Assert.True(output.IsHeld.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken), "it is held up");
        engine.OutputDevice = _headphones.Device;
        Assert.Equal(AudioError.None, engine.ReopenOutput());
        engine.SwitchToPrepared();

        var asking = new Thread(() => more());
        asking.Start();
        var waits = 0; // looks at it in a row that found it waiting: a brief wait for a lock is not the one for the disk
        Assert.True(SpinWait.SpinUntil(() =>
        {
            Thread.Sleep(5);
            waits = asking.ThreadState.HasFlag(System.Threading.ThreadState.WaitSleepJoin) ? waits + 1 : 0;
            return waits == 20;
        }, TimeSpan.FromSeconds(20)), "it waits for the disk");
        meanwhile?.Invoke();
        output.IsLetGo.Set();
        asking.Join();
        return failures;
    }

    [Theory]
    [InlineData("seek", 1.5)]
    [InlineData("move", 2)]
    [InlineData("seek and move", 1.5)]
    public async Task A_file_that_waits_for_its_disk_can_be_asked_for_more(string more, double seconds)
    {
        var output = new HeldUpInTheNext(_capture);
        using var engine = new AudioEngine(output, output);

        var failures = await PlayTheNextFromASlowDiskAsync(output, engine, () =>
        {
            if (more.StartsWith("seek", StringComparison.Ordinal)) engine.PrepareSeek(TimeSpan.FromSeconds(0.5));
            if (more.EndsWith("move", StringComparison.Ordinal))
            {
                engine.OutputDevice = _speakers.Device;
                engine.ReopenOutput();
            }

            if (more.StartsWith("seek", StringComparison.Ordinal)) engine.SwitchToPrepared();
        });

        Assert.Equal(AudioError.None, engine.Play());
        TakeUntil(() => engine.HasEnded || failures.Count > 0, "it has ended");
        Assert.Empty(failures);
        Assert.Equal(seconds * _capture.OpenDevice!.SampleRate, _heard.Count / 2, tolerance: 4.0);
        AssertIsTone(0, (_heard.Count / 2) - 100, TimeSpan.FromSeconds(2 - seconds), _capture.OpenDevice.SampleRate);
    }

    [Fact]
    public async Task A_file_that_can_not_be_opened_again_says_why_also_after_a_seek()
    {
        var output = new HeldUpInTheNext(_capture);
        using var engine = new AudioEngine(output, output);
        var path = Path.Combine(_folder, "2.flac");

        var failures = await PlayTheNextFromASlowDiskAsync(output, engine, () => engine.Seek(TimeSpan.FromSeconds(0.5)), meanwhile: () =>
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            file.SetLength(0);
            file.Write(new byte[100_000]);
        });

        Assert.True(SpinWait.SpinUntil(() => { lock (failures) return failures.Count > 0; }, TimeSpan.FromSeconds(20)), "it has failed"); // on the file's thread
        var why = engine.Open(path); // the same said by an opening of its own
        Assert.NotEqual(AudioError.None, why.Error);
        var failure = Assert.Single(failures);
        Assert.Equal((why.Error, why.Message), (failure.Error, failure.Message));
    }

    [Fact]
    public async Task A_file_that_ended_before_the_next_was_ready_does_not_end_again()
    {
        Start(Tone("1.flac", FileRate / 2));
        TakeToEnd();

        MoveTo(_headphones);

        Assert.True(_engine.HasEnded);
        var before = _heard.Count / 2;
        await FollowWithAsync(Tone("2.flac", FileRate, first: 0));
        TakeUntil(() => Volatile.Read(ref _joins) == 1, "it has joined");
        _engine.FollowJoin();
        TakeUntil(() => Volatile.Read(ref _ends) == 2, "the next has ended"); // and not the first once more
        Assert.InRange((_heard.Count / 2) - before, 96000 - 1, 96000 + 3);
    }

    [Theory]
    [InlineData(0.1)] // both fade
    [InlineData(0.7)] // only the old one still does
    public async Task A_crossfade_goes_on_from_the_gains_it_has_reached(double seconds)
    {
        const float Level = 0.5f;
        string Constant(string name, double length, int left, int right) =>
            TestMedia.WriteWav(_folder, name, 48000, (int)(length * 48000), _ => ((short)(left * 16384), (short)(right * 16384)));
        Start(Constant("old.wav", 2, 1, 0));
        await FollowWithAsync(Constant("new.wav", 4, 0, 1), new Crossfade(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(0.5)));
        Take(48000 + (int)(seconds * 48000));
        Assert.NotNull(_engine.FollowJoin());

        var moved = MoveTo(_headphones);
        TakeToEnd();

        // The rest: the new file to its end, and the old one as it would have been.
        Assert.InRange((_heard.Count / 2) - moved, (2 * ((5 * 48000) - moved)) - 1, (2 * ((5 * 48000) - moved)) + 3);
        for (var i = moved + 480; i < _heard.Count / 2; i++)
        {
            var at = (moved - 48000 + ((i - moved) / 2.0)) / 48000; // seconds of the overlap
            var (old, rising) = (Math.Max(0, 1 - at), Math.Min(1, at * 2));
            var sum = Math.Max(1, old + rising);
            Assert.True(
                Math.Abs(_heard[i * 2] - (old / sum * Level)) < 1e-3 && Math.Abs(_heard[(i * 2) + 1] - (rising / sum * Level)) < 1e-3,
                $"at {at} s: ({_heard[i * 2]}, {_heard[(i * 2) + 1]}), not ({old / sum * Level}, {rising / sum * Level})");
        }
    }

    [Fact]
    public void A_seek_that_is_prepared_leads_to_its_place()
    {
        Start(Tone("tone.flac", 3 * FileRate));
        Take(24000);
        _engine.PrepareSeek(TimeSpan.FromSeconds(2));

        MoveTo(_headphones);
        Assert.InRange(_engine.Position, TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(1.6)); // still of the old place
        Drain();
        var before = _heard.Count / 2;
        _engine.SwitchToPrepared();

        Assert.Equal(TimeSpan.FromSeconds(2), _engine.Position);
        TakeToEnd();
        Assert.InRange((_heard.Count / 2) - before, 96000 - 1, 96000 + 3);
        AssertIsTone(before, _heard.Count / 2, TimeSpan.FromSeconds(2), 96000);
    }

    [Fact]
    public void A_fade_out_goes_on_and_is_reported()
    {
        var faded = 0;
        _engine.FadedOut += (_, _) => Interlocked.Increment(ref faded);
        Start(Tone("tone.flac", 3 * FileRate));
        Take(24000);
        _engine.FadeOut(TimeSpan.FromMilliseconds(500));
        Take(4800);

        var moved = MoveTo(_headphones);
        TakeUntil(() => Volatile.Read(ref faded) == 1, "it is silent");

        // 500 ms of it in all.
        Assert.Equal(48000, (_heard.Count / 2) - moved + (2 * (moved - 24000)), tolerance: 4.0);
        Assert.InRange(_engine.Position.TotalSeconds, 0.9999, 1.0001);
    }

    [Fact]
    public void The_equaliser_acts_at_the_new_rate()
    {
        var curve = new FileEqualiser { Curve = new EqualiserCurve(0, 0, 0, 0, 0, 6, 0, 0, 0, 0, 0) }; // around 500 Hz
        var path = Tone("tone.flac", 3 * FileRate);
        Start(path, curve);
        Take(24000);
        _engine.Pause();
        MoveTo(_headphones);
        var before = _heard.Count;
        _engine.Play();
        Take(48000);
        var moved = _heard.Skip(before).ToArray();

        _engine.Open(path, curve); // on the same device
        _engine.Seek(TimeSpan.FromSeconds(0.5));
        _engine.Play();
        Take(48000);

        var expected = _heard.TakeLast(48000 * 2).ToArray();
        for (var i = 9600 * 2; i < expected.Length; i++) Assert.Equal(expected[i], moved[i], 1e-4f); // from 100 ms on
    }

    [Fact]
    public void An_output_that_takes_no_frames_any_more_holds_nothing_up()
    {
        Start(Tone("tone.flac", 3 * FileRate));
        Take(4800);
        _engine.OutputDevice = _headphones.Device;

        var started = Stopwatch.GetTimestamp();
        Assert.Equal(AudioError.None, _engine.ReopenOutput()); // while nobody drains

        Assert.InRange(Stopwatch.GetElapsedTime(started), TimeSpan.Zero, TimeSpan.FromSeconds(10)); // no need of a fade's 3 s, but a busy machine
        Assert.Equal(TimeSpan.FromSeconds(0.1), _engine.Position);
        Take(4800);
    }

    [Fact]
    public void A_device_that_does_not_open_leaves_the_engine_closed_and_says_why()
    {
        var broken = Device("broken", 48000) with { FailsToOpen = true };
        _capture.Devices = [_speakers, broken];
        Start(Tone("tone.flac", 3 * FileRate));
        Take(4800);

        MoveTo(broken, AudioError.NoOutputDevice);

        Assert.Equal(TimeSpan.Zero, _engine.Position);
        Assert.Equal(AudioError.OutputFailed, _engine.Play()); // nothing is open
        Assert.Equal(AudioError.NoOutputDevice, _engine.Open(Tone("again.flac", FileRate)).Error);
        _engine.OutputDevice = null;
        Start(Path.Combine(_folder, "again.flac"));
        TakeToEnd();
    }

    [Fact]
    public void With_nothing_open_there_is_nothing_to_move()
    {
        MoveTo(_headphones);

        Assert.Null(_capture.OpenDevice);
        Start(Tone("tone.flac", FileRate));
        Assert.Equal(_headphones, _capture.OpenDevice);
    }

    // ------------------------------------------------------------------ finding it

    [Fact]
    public void A_missing_device_leaves_the_default_one_playing_until_it_is_back()
    {
        _capture.Devices = [_speakers];
        _engine.OutputDevice = _headphones.Device;
        Start(Tone("tone.flac", FileRate));

        Assert.Equal(_speakers, _capture.OpenDevice);
        Assert.Equal(_headphones.Device, _engine.MissingDevice);
        Assert.Equal(_headphones.Device, _engine.OutputDevice);
        Assert.False(_engine.HasMissingDeviceReturned);

        _capture.Devices = [_speakers, _headphones];
        Assert.True(_engine.HasMissingDeviceReturned);
        Assert.Equal(_speakers, _capture.OpenDevice);
        Start(Path.Combine(_folder, "tone.flac"));
        Assert.Equal(_headphones, _capture.OpenDevice);
        Assert.Null(_engine.MissingDevice);
    }

    [Fact]
    public void A_device_is_not_missing_because_the_system_does_not_say_which_there_are()
    {
        _capture.FailsToList = true;
        _engine.OutputDevice = _headphones.Device;
        Start(Tone("tone.flac", FileRate));

        Assert.Equal(_headphones, _capture.OpenDevice);
        Assert.Null(_engine.MissingDevice);
        Assert.False(_engine.HasMissingDeviceReturned);

        _capture.Devices = [_speakers]; // it is gone, and that is found out by opening it
        Assert.Equal(AudioError.NoOutputDevice, _engine.Open(Path.Combine(_folder, "tone.flac")).Error);
        _capture.FailsToList = false;
        Start(Path.Combine(_folder, "tone.flac"));
        Assert.Equal((_speakers, _headphones.Device), (_capture.OpenDevice, _engine.MissingDevice));
        _capture.FailsToList = true;
        Assert.False(_engine.HasMissingDeviceReturned); // nobody knows
    }

    [Fact]
    public void A_saved_device_is_found_by_its_identifier_and_then_by_its_name()
    {
        AudioDevice first = new("1", "Speakers"), second = new("2", "Speakers"), other = new("3", "Headphones");
        AudioDevice[] devices = [first, second, other];

        Assert.Equal(second, second.FindIn(devices)); // not the first with its name
        Assert.Equal(second, new AudioDevice("2", "What it was called").FindIn(devices));
        Assert.Equal(other, new AudioDevice("What it was", "Headphones").FindIn(devices));
        Assert.Equal(other, new AudioDevice("3", "Speakers").FindIn(devices)); // the identifier counts more
        Assert.Null(new AudioDevice("4", "Television").FindIn(devices));
    }

    // ------------------------------------------------------------------ the default device

    [Fact]
    public void The_default_device_is_the_one_the_system_has_now()
    {
        var changes = 0;
        _engine.DefaultDeviceChanged += (_, _) => Interlocked.Increment(ref changes);
        Start(Tone("tone.flac", 3 * FileRate));
        Take(24000);
        Assert.False(_engine.HasDefaultDeviceMoved);

        _capture.SimulateDefaultDevice(_headphones);

        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref changes) == 1, TimeSpan.FromSeconds(20)));
        Assert.True(_engine.HasDefaultDeviceMoved);
        MoveTo(null);
        Assert.Equal(_headphones, _capture.OpenDevice);
        Assert.False(_engine.HasDefaultDeviceMoved);
        TakeToEnd();
    }

    [Fact]
    public void A_chosen_device_is_kept_whatever_the_default_one_is()
    {
        _engine.OutputDevice = _speakers.Device;
        Start(Tone("tone.flac", FileRate));

        _capture.SimulateDefaultDevice(_headphones);

        Assert.False(_engine.HasDefaultDeviceMoved);
    }

    // ------------------------------------------------------------------ a device thread

    [Fact]
    public void The_null_output_moves_again_and_again_while_it_plays()
    {
        using var output = new NullAudioOutput();
        using var engine = new AudioEngine(output, NullLogger<AudioEngine>.Instance);
        var device = Assert.Single(output.ListDevices()!);
        Assert.Equal(AudioError.None, engine.Open(Tone("tone.flac", 20 * FileRate)).Error);
        Assert.Equal(AudioError.None, engine.Play());
        var last = TimeSpan.Zero;
        for (var i = 0; i < 6; i++)
        {
            Assert.True(SpinWait.SpinUntil(() => engine.Position > last, TimeSpan.FromSeconds(20)), "it plays");
            engine.OutputDevice = i % 2 == 0 ? device : null;
            Assert.Equal(AudioError.None, engine.ReopenOutput());
            Assert.Null(engine.MissingDevice);
            Assert.True(engine.Position >= last);
            last = engine.Position;
        }

        Assert.False(engine.HasOutputFailed);
    }

    [Fact]
    public void Listing_the_devices_of_this_computer_opens_none()
    {
        // There may be none, as in CI; each that there is can be told apart and shown.
        var list = AudioDevice.List();
        foreach (var devices in new[] { list.In(isExclusive: false), list.In(isExclusive: true) })
        {
            Assert.All(devices, device => Assert.False(string.IsNullOrWhiteSpace(device.Id) || string.IsNullOrWhiteSpace(device.Name)));
            Assert.Equal(devices.Count, devices.Select(device => device.Id).Distinct().Count());
            TestContext.Current.TestOutputHelper?.WriteLine(string.Join(Environment.NewLine, devices));
        }
    }

    // As on Linux: a sound server has the devices of shared mode, and exclusive mode those of the cards.
    private static readonly AudioDevice BuiltIn = new("sink-1", "Built-in Audio"), Usb = new("sink-2", "USB DAC Stereo"), Headset = new("sink-3", "Headset");
    private static readonly AudioDevice Hdmi = new("hw:CARD=PCH,DEV=3", "PCH, HDMI 0"), Analog = new("hw:CARD=PCH,DEV=0", "PCH, Analog"), UsbCard = new("hw:CARD=DAC,DEV=0", "USB DAC, Audio");

    private static AudioDeviceList ServerAndCards(AudioDevice? defaultDevice) =>
        new([BuiltIn, Usb, Headset], defaultDevice) { ForExclusive = [new(Hdmi, []), new(Analog, [BuiltIn]), new(UsbCard, [Usb])] };

    [Fact]
    public void The_same_device_is_chosen_in_the_other_mode_under_its_own_identifier_there()
    {
        var list = ServerAndCards(BuiltIn);
        Assert.Equal([Hdmi, Analog, UsbCard], list.In(isExclusive: true));
        Assert.Equal([BuiltIn, Usb, Headset], list.In(isExclusive: false));

        Assert.Equal(UsbCard, list.Counterpart(Usb, isExclusive: true));
        Assert.Equal(Usb, list.Counterpart(UsbCard, isExclusive: false));
        Assert.Equal(UsbCard, list.Counterpart(UsbCard, isExclusive: true));
        Assert.Equal(Usb, list.Counterpart(Usb, isExclusive: false));
        Assert.Null(list.Counterpart(null, isExclusive: false));
        Assert.Null(list.Counterpart(Hdmi, isExclusive: false)); // the server doesn't have it: the default one

        var gone = new AudioDevice("hw:CARD=Gone,DEV=0", "Gone");
        Assert.Equal(gone, list.Counterpart(gone, isExclusive: true));
        Assert.Equal(gone, list.Counterpart(gone, isExclusive: false));
    }

    [Fact]
    public void Each_of_several_outputs_of_one_card_leads_to_it_and_it_leads_to_the_default_one()
    {
        AudioDevice second = new("sink-4", "USB DAC Line 2");
        AudioDeviceList List(AudioDevice? defaultDevice) => new([BuiltIn, Usb, second], defaultDevice) { ForExclusive = [new(Hdmi, []), new(Analog, [BuiltIn]), new(UsbCard, [Usb, second])] };

        Assert.All(new[] { Usb, second }, line => Assert.Equal(UsbCard, List(BuiltIn).Counterpart(line, isExclusive: true)));
        Assert.All(new[] { Usb, second }, line => Assert.Equal(UsbCard, List(line).Counterpart(null, isExclusive: true)));
        Assert.All(new[] { Usb, second }, line => Assert.Equal(line, List(line).Counterpart(UsbCard, isExclusive: false)));
        Assert.Equal(Usb, List(BuiltIn).Counterpart(UsbCard, isExclusive: false));
    }

    [Fact]
    public void Exclusive_mode_starts_on_the_device_in_use_or_else_on_the_first()
    {
        Assert.Equal(UsbCard, ServerAndCards(Usb).Counterpart(null, isExclusive: true));
        Assert.Equal(UsbCard, ServerAndCards(Usb).Counterpart(Headset, isExclusive: true)); // which is no card
        Assert.Equal(Hdmi, ServerAndCards(Headset).Counterpart(null, isExclusive: true));
        Assert.Equal(Hdmi, ServerAndCards(null).Counterpart(null, isExclusive: true));
        Assert.Null((ServerAndCards(Usb) with { ForExclusive = [] }).Counterpart(Usb, isExclusive: true));

        // Elsewhere both modes have the same devices.
        var list = new AudioDeviceList([BuiltIn, Usb], Usb);
        Assert.Equal(Usb, list.Counterpart(null, isExclusive: true));
        Assert.Equal(BuiltIn, list.Counterpart(BuiltIn, isExclusive: true));
        Assert.Null(AudioDeviceList.Empty.Counterpart(null, isExclusive: true));
    }
}
