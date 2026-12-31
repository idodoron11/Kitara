using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.Audio.Tests;

/// <summary>An output that is open exclusively: the integers a device gets, and the rate it runs at, from a capture output that acts as such devices.</summary>
public sealed partial class ExclusiveTests : IDisposable
{
    private const int Cd = 44100;

    private readonly string _folder = TestMedia.TempFolder();
    private readonly CaptureAudioOutput _capture = new();
    private readonly ListenedOutput _output;
    private readonly InstantTime _time = new();
    private readonly AudioEngine _engine;
    private readonly List<int> _heard = [];
    private readonly CaptureDevice _dac;
    private readonly List<int> _openedAt = []; // the frames heard at each opening of the device
    private int _joins, _ends;

    public ExclusiveTests()
    {
        _dac = new(new AudioDevice("id of dac", "dac"), 48000, Opening: () => _openedAt.Add(_heard.Count / 2)) { ExclusiveRates = [Cd, 48000, 96000] };
        _capture.Devices = [new(new AudioDevice("id of speakers", "speakers"), 48000), _dac];
        _output = new ListenedOutput(_capture);
        _engine = new AudioEngine(_output, NullLogger<AudioEngine>.Instance, _time) { OutputDevice = _dac.Device, OutputIsExclusive = true };
        _engine.Joined += (_, _) => Interlocked.Increment(ref _joins);
        _engine.Ended += (_, _) => Interlocked.Increment(ref _ends);
    }

    public void Dispose()
    {
        _engine.Dispose();
        _capture.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    // ------------------------------------------------------------------ listening

    private int Drain(int frames)
    {
        var buffer = new int[frames * 2];
        var got = _capture.Drain(buffer);
        _heard.AddRange(buffer.AsSpan(0, got * 2));
        return got;
    }

    private void TakeUntil(Func<bool> condition, string what, int most = int.MaxValue)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        var until = most == int.MaxValue ? most : (_heard.Count / 2) + most;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"timed out waiting until {what}");
            if (Drain(Math.Min(480, until - (_heard.Count / 2))) == 0) Thread.Sleep(1);
        }
    }

    private void Take(int frames)
    {
        var until = (_heard.Count / 2) + frames;
        TakeUntil(() => _heard.Count / 2 == until, "the frames are there", frames);
    }

    private void TakeToEnd(int ends = 1) => TakeUntil(() => Volatile.Read(ref _ends) == ends, "it has ended");

    private void Start(string path, IFileEqualiser? equaliser = null)
    {
        Assert.Equal(AudioError.None, _engine.Open(path, equaliser).Error);
        Assert.Equal(AudioError.None, _engine.Play());
    }

    private async Task PrepareNextAsync(string path) => Assert.Equal(AudioError.None, (await _engine.PrepareNextAsync(path)).Error);

    private AudioError Reopen()
    {
        Assert.True(SpinWait.SpinUntil(() => _output.HasFrames(960), TimeSpan.FromSeconds(20)), "there is enough to fall silent with");
        _output.Listen = () => _capture.Format.IsExclusive ? Drain(48) : _capture.Drain(new float[96]);
        var error = _engine.ReopenOutput();
        _output.Listen = null;
        return error;
    }

    // ------------------------------------------------------------------ files

    /// <summary>Noise over the whole range, with the highest and the lowest value again and again.</summary>
    private static int[] Noise(int frames, int bits, int seed)
    {
        var random = new Random(seed);
        var full = 1 << (bits - 1);
        var samples = new int[frames * 2];
        for (var i = 0; i < samples.Length; i++)
            samples[i] = (i % 11) switch { 2 => full - 1, 7 => -full, _ => random.Next(-full, full) };
        return samples;
    }

    /// <summary>A file of noise, and what a device gets of it.</summary>
    private (string Path, int[] Samples) File(string name, int rate, int bits = 16, int frames = 12000, int seed = 1)
    {
        var samples = Noise(frames, bits, seed);
        return (TestMedia.WritePcm(_folder, name, rate, bits, samples), [.. samples.Select(sample => sample << (32 - bits))]);
    }

    /// <summary>What was heard from a frame on is exactly these samples, one after another.</summary>
    private void AssertHeard(int fromFrame, params int[][] samples)
    {
        var expected = samples.SelectMany(part => part).ToArray();
        var heard = _heard.Skip(fromFrame * 2).Take(expected.Length).ToArray();
        Assert.Equal(expected.Length, heard.Length);
        var differs = Enumerable.Range(0, expected.Length).FirstOrDefault(i => heard[i] != expected[i], -1);
        Assert.True(differs < 0, differs < 0 ? "" : $"sample {differs} of {expected.Length} is {heard[differs]}, not {expected[differs]}");
    }

    // ------------------------------------------------------------------ what the device gets

    [Theory]
    [InlineData(16, false)]
    [InlineData(16, true)]
    [InlineData(24, false)]
    [InlineData(24, true)]
    public void Every_sample_arrives_unchanged_without_an_equaliser_or_with_a_flat_one(int bits, bool isFlat)
    {
        var (path, samples) = File("noise.wav", Cd, bits, frames: Cd * 3 / 2); // more than a deck holds

        Start(path, isFlat ? new FileEqualiser { Curve = EqualiserCurve.Flat } : null);
        TakeToEnd();

        Assert.Equal(new AudioFormat(Cd, 2, IsExclusive: true), _capture.Format);
        Assert.Equal(samples.Length, _heard.Count);
        AssertHeard(0, samples);
    }

    [Theory]
    [InlineData(16)]
    [InlineData(24)]
    public void Every_sample_of_a_mono_file_arrives_unchanged_on_both_channels(int bits)
    {
        var mono = Noise(6000, bits, seed: 1);
        Start(TestMedia.WritePcm(_folder, "mono.wav", Cd, bits, mono, channels: 1));
        TakeToEnd();

        Assert.Equal(mono.Length * 2, _heard.Count);
        AssertHeard(0, [.. mono.SelectMany(sample => Enumerable.Repeat(sample << (32 - bits), 2))]);
    }

    [Fact]
    public void A_file_of_six_channels_is_mixed_down_to_two()
    {
        // Front left, front right, centre, low frequencies, side left, side right: one after another, each alone.
        const int level = 1 << 12, each = 100;
        var samples = new int[6 * each * 6];
        for (var i = 0; i < 6 * each; i++) samples[(i * 6) + (i / each)] = level;
        Start(TestMedia.WritePcm(_folder, "six.wav", Cd, 16, samples, channels: 6));
        TakeToEnd();

        double[] left = [1, 0, Math.Sqrt(0.5), 0, Math.Sqrt(0.5), 0], right = [0, 1, Math.Sqrt(0.5), 0, 0, Math.Sqrt(0.5)];
        for (var i = 0; i < 6 * each; i++)
        {
            Assert.Equal(left[i / each], _heard[i * 2] / (level * 65536.0), 1e-6);
            Assert.Equal(right[i / each], _heard[(i * 2) + 1] / (level * 65536.0), 1e-6);
        }
    }

    [Fact]
    public void The_device_runs_at_the_rate_of_the_file()
    {
        foreach (var rate in (int[])[96000, Cd, 48000])
        {
            Start(File($"{rate}.wav", rate).Path);
            Assert.Equal(rate, _capture.Format.SampleRate);
        }
    }

    [Fact]
    public void What_is_above_full_scale_is_cut_off_there()
    {
        Start(File("noise.wav", Cd).Path, new FileEqualiser { Curve = new EqualiserCurve(12, new double[10]) });

        TakeToEnd();

        Assert.Contains(int.MaxValue, _heard);
        Assert.Contains(int.MinValue, _heard);
        Assert.InRange(_heard.Zip(File("same.wav", Cd).Samples).Count(pair => Math.Sign(pair.First) != Math.Sign(pair.Second)), 0, 5); // and doesn't turn around
    }

    // ------------------------------------------------------------------ a refused rate

    [Fact]
    public void A_file_whose_rate_the_device_refuses_is_resampled_to_its_own_and_that_is_not_tried_again()
    {
        var odd = File("odd.wav", 32000, frames: 32000).Path;
        Start(odd);
        Assert.Equal(48000, _capture.Format.SampleRate);
        TakeToEnd();
        Assert.InRange(_heard.Count / 2, 48000 - 2, 48000 + 2);

        var asked = new AskedRates(_capture);
        using var engine = new AudioEngine(asked, NullLogger<AudioEngine>.Instance) { OutputDevice = _dac.Device, OutputIsExclusive = true };
        engine.Open(odd);
        engine.Open(odd);
        engine.Open(File("cd.wav", Cd).Path);

        Assert.Equal([32000, 48000, Cd], asked.Rates);
    }

    private sealed class AskedRates(IAudioOutput inner) : ForwardingOutput(inner)
    {
        public List<int> Rates { get; } = [];

        public override AudioOutputResult Open(AudioFormat format, AudioDevice? device)
        {
            Rates.Add(format.SampleRate);
            return base.Open(format, device);
        }
    }

    [Theory]
    [InlineData(32000, 32000)]
    [InlineData(32000, 48000)]
    [InlineData(48000, 32000)]
    public async Task A_resampled_file_joins_one_at_the_rate_that_is_used(int first, int second)
    {
        _engine.Open(File("learns.wav", 32000).Path); // that it is refused
        _openedAt.Clear();
        Start(File("1.wav", first, frames: first).Path);
        await PrepareNextAsync(File("2.wav", second, frames: second, seed: 2).Path);

        Assert.True(_engine.CanJoinPrepared);
        _engine.JoinPrepared();
        TakeUntil(() => Volatile.Read(ref _joins) == 1, "it has joined");
        _engine.FollowJoin();
        TakeToEnd();

        Assert.Single(_openedAt);
        Assert.InRange(_heard.Count / 2, 96000 - 4, 96000 + 4);
    }

    // ------------------------------------------------------------------ what the device still holds when it stops or closes

    /// <summary>Notes for each stop and close of a running output whether all had been heard by then.</summary>
    private sealed class StopsOutput(IAudioOutput inner) : ListenedOutput(inner)
    {
        public List<string> Stops { get; } = [];

        public override AudioOutputResult Stop()
        {
            Stops.Add(IsSilenced ? "paused in silence" : "paused too soon");
            return base.Stop();
        }

        public override void Close()
        {
            if (Format != default) Stops.Add(IsSilenced ? "closed in silence" : "closed too soon");
            base.Close();
        }
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)] // at the end of a file
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, true, false)]
    public void A_device_plays_out_before_it_stops_or_closes(bool pauses, bool atEnd, bool isExclusive)
    {
        _capture.SimulatedTicks = 1; // as a device, which takes frames by itself
        int TakeFrames(int count) => isExclusive ? Drain(count) : _capture.Drain(new float[count * 2]);
        var output = new StopsOutput(_capture) { Listen = () => TakeFrames(480) };
        using var engine = new AudioEngine(output, NullLogger<AudioEngine>.Instance) { OutputDevice = _dac.Device, OutputIsExclusive = isExclusive };
        Assert.Equal(AudioError.None, engine.Open(File("1.wav", Cd, frames: 960).Path).Error);
        Assert.Equal(AudioError.None, engine.Play());
        Assert.True(SpinWait.SpinUntil(() => TakeFrames(100) == 0 || !atEnd, TimeSpan.FromSeconds(20)), "it is over");
        if (atEnd) Assert.True(SpinWait.SpinUntil(() => engine.HasEnded, TimeSpan.FromSeconds(20)), "it has ended");

        if (pauses) engine.Pause();
        else engine.Close();

        Assert.Equal([pauses ? "paused in silence" : "closed in silence"], output.Stops);
        if (!pauses) return;
        engine.Close(); // which has nothing to wait for
        Assert.Equal(["paused in silence", "closed in silence"], output.Stops);
    }

    [Fact]
    public void A_device_that_is_stuck_or_lost_holds_up_a_pause_and_a_close_no_longer_than_the_limit()
    {
        Start(File("1.wav", Cd).Path); // and nobody takes a frame
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(AudioError.None, _engine.Pause());
        _engine.Close();
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(5)); // the limit is 0.2 s; a busy computer adds to it

        Start(File("2.wav", Cd).Path);
        _capture.SimulateDeviceLost("gone");
        _engine.Close();
        Assert.Equal(default, _capture.Format);
    }

    // ------------------------------------------------------------------ one file after another

    [Fact]
    public async Task Two_files_of_one_rate_join_without_a_gap_and_unchanged()
    {
        var (first, second) = (File("1.wav", Cd), File("2.wav", Cd, bits: 24, seed: 2));
        Start(first.Path);
        await PrepareNextAsync(second.Path);
        _engine.JoinPrepared();
        TakeUntil(() => Volatile.Read(ref _joins) == 1, "it has joined");
        _engine.FollowJoin();
        TakeToEnd();

        Assert.Single(_openedAt);
        Assert.Equal(first.Samples.Length + second.Samples.Length, _heard.Count);
        AssertHeard(0, first.Samples, second.Samples);
    }

    [Fact]
    public async Task Two_files_of_one_rate_overlap_in_a_crossfade()
    {
        Start(File("1.wav", Cd, frames: Cd).Path);
        await PrepareNextAsync(File("2.wav", Cd, frames: Cd, seed: 2).Path);
        _engine.JoinPrepared(new Crossfade(TimeSpan.FromSeconds(0.5), TimeSpan.Zero));
        TakeUntil(() => Volatile.Read(ref _joins) == 1, "it has joined");
        _engine.FollowJoin();
        TakeToEnd();

        Assert.Single(_openedAt);
        Assert.InRange(_heard.Count / 2, (Cd * 3 / 2) - 2, (Cd * 3 / 2) + 2);
    }

    [Theory]
    [InlineData(96000)]
    [InlineData(32000)] // refused, which nobody knows yet
    public async Task Before_a_file_of_another_rate_the_first_plays_to_its_end_and_the_device_is_opened_again(int rate)
    {
        var (first, second) = (File("1.wav", Cd), File("2.wav", rate, seed: 2));
        Start(first.Path);
        await PrepareNextAsync(second.Path);

        Assert.False(_engine.CanJoinPrepared);
        Assert.Throws<InvalidOperationException>(() => _engine.JoinPrepared());
        TakeToEnd();
        Assert.Equal(0, _joins);
        Assert.Equal(first.Samples.Length, _heard.Count);
        AssertHeard(0, first.Samples);

        _output.Listen = () => Drain(48);
        Assert.Equal(AudioError.None, _engine.SwitchToPrepared());
        _output.Listen = null;
        var start = _heard.Count / 2;
        Assert.Equal([0, start], _openedAt);
        Assert.Equal(TimeSpan.Zero, _engine.Position);
        Assert.Equal(0, Drain(480)); // it waits for Play
        Assert.Equal(AudioError.None, _engine.Play());
        TakeToEnd(2);

        Assert.All(_heard.Skip(first.Samples.Length).Take((start * 2) - first.Samples.Length), sample => Assert.Equal(0, sample));
        if (rate == 96000)
        {
            Assert.Equal(second.Samples.Length, _heard.Count - (start * 2));
            AssertHeard(start, second.Samples); // from its first sample, and without a fade
        }
        else
        {
            Assert.InRange((_heard.Count / 2) - start, 18000 - 2, 18000 + 2);
        }
    }

    [Fact]
    public async Task A_file_of_another_rate_that_waits_can_be_dropped_or_replaced()
    {
        var first = File("1.wav", Cd);
        var same = File("3.wav", Cd, seed: 3);
        Start(first.Path);
        await PrepareNextAsync(File("2.wav", 96000).Path);
        _engine.DropPrepared();
        await PrepareNextAsync(File("2.wav", 96000).Path);
        await PrepareNextAsync(same.Path);
        Assert.True(_engine.CanJoinPrepared);
        _engine.JoinPrepared();
        TakeUntil(() => Volatile.Read(ref _joins) == 1, "it has joined");
        _engine.FollowJoin();
        TakeToEnd();

        AssertHeard(0, first.Samples, same.Samples);
    }

    [Fact]
    public async Task One_that_waits_for_its_rate_and_is_dropped_is_not_read_to_its_end_for_its_length()
    {
        var raw = FormatMedia.Create(_folder, ".aac")!; // of 44.1 kHz, and its length is estimated
        var counts = new CountHoldingLogger([raw.Path]);
        using var engine = new AudioEngine(_output, counts) { OutputDevice = _dac.Device };
        Assert.Equal(AudioError.None, engine.Open(File("1.wav", 96000).Path).Error);
        Assert.Equal(AudioError.None, (await engine.PrepareNextAsync(raw.Path)).Error);
        engine.JoinPrepared();
        counts.WaitUntilAllAreHeld();
        engine.OutputIsExclusive = true;
        Assert.Equal(AudioError.None, engine.ReopenOutput());
        Assert.False(engine.CanJoinPrepared);

        engine.DropPrepared();
        counts.Release(raw.Path);
        engine.Close(); // waits for the count

        Assert.False(counts.HasCounted);
    }

    [Fact]
    public async Task When_the_device_is_taken_meanwhile_the_file_of_another_rate_closes_with_an_error()
    {
        Start(File("1.wav", Cd).Path);
        await PrepareNextAsync(File("2.wav", 96000).Path);
        TakeToEnd();
        _capture.Devices = [_dac with { IsTaken = true }];

        Assert.Equal(AudioError.NoOutputDevice, _engine.SwitchToPrepared());

        Assert.Equal(default, _capture.Format);
        Assert.Equal(AudioError.OutputFailed, _engine.Play());
        System.IO.File.Delete(Path.Combine(_folder, "1.wav")); // both are closed
        System.IO.File.Delete(Path.Combine(_folder, "2.wav"));
    }

    // ------------------------------------------------------------------ why it isn't had, and shared mode

    [Fact]
    public void The_output_says_whether_a_device_is_in_use_or_refuses()
    {
        CaptureDevice With(CaptureDevice device)
        {
            _capture.Devices = [device];
            return device;
        }

        var exclusive = new AudioFormat(Cd, 2, IsExclusive: true);
        Assert.Equal(AudioOutputError.DeviceInUse, _capture.Open(exclusive, With(_dac with { IsInUse = true }).Device).Error);
        Assert.Equal(AudioOutputError.ExclusiveRefused, _capture.Open(exclusive, With(_dac with { RefusesExclusive = true }).Device).Error);
        Assert.Equal(AudioOutputError.None, _capture.Open(new AudioFormat(0, 2), _dac.Device).Error);
    }

    private CaptureDevice Denies(ExclusiveDenial why, bool alsoSharedMode = false) =>
        _dac with { IsInUse = why == ExclusiveDenial.InUse, RefusesExclusive = why == ExclusiveDenial.Refused, IsTaken = alsoSharedMode };

    [Theory]
    [InlineData(ExclusiveDenial.InUse)]
    [InlineData(ExclusiveDenial.Refused)]
    public void A_device_that_is_not_had_exclusively_plays_in_shared_mode_at_its_own_rate_until_it_is_to_be_tried_again(ExclusiveDenial why)
    {
        _capture.Devices = [_capture.Devices[0], Denies(why)];
        var path = File("1.wav", Cd, frames: Cd).Path;
        Start(path);

        Assert.Equal((new AudioFormat(48000, 2), _dac.Device, why), (_capture.Format, _capture.OpenDevice!.Device, _engine.ExclusiveDenial));
        TakeShared(48000 - 2);

        _capture.Devices = [_capture.Devices[0], _dac];
        Start(path);
        Assert.Equal((new AudioFormat(48000, 2), why), (_capture.Format, _engine.ExclusiveDenial));

        _engine.TryExclusiveAgain();
        Start(path);
        Assert.Equal((new AudioFormat(Cd, 2, IsExclusive: true), null), (_capture.Format, _engine.ExclusiveDenial));
        Assert.True(_engine.OutputIsExclusive);
    }

    [Theory]
    [InlineData(ExclusiveDenial.InUse)]
    [InlineData(ExclusiveDenial.Refused)]
    public async Task In_shared_mode_instead_files_of_several_rates_join(ExclusiveDenial why)
    {
        _capture.Devices = [Denies(why)];
        Start(File("1.wav", Cd, frames: Cd).Path);
        await PrepareNextAsync(File("2.wav", 96000, frames: 96000).Path);

        Assert.True(_engine.CanJoinPrepared);
        _engine.JoinPrepared();
        TakeShared(48000 + 4800);

        Assert.True(_engine.HasJoined);
        Assert.Single(_openedAt.Distinct());
    }

    [Theory]
    [InlineData(ExclusiveDenial.InUse)]
    [InlineData(ExclusiveDenial.Refused)]
    public async Task When_that_happens_before_a_file_of_another_rate_it_plays_from_its_first_sample_in_shared_mode(ExclusiveDenial why)
    {
        Start(File("1.wav", Cd).Path);
        await PrepareNextAsync(File("2.wav", 48000, seed: 2).Path);
        TakeToEnd();
        _capture.Devices = [Denies(why)];
        _output.Listen = () => Drain(48);

        Assert.Equal(AudioError.None, _engine.SwitchToPrepared());
        Assert.Equal(AudioError.None, _engine.Play());

        Assert.Equal((new AudioFormat(48000, 2), why), (_capture.Format, _engine.ExclusiveDenial));
        var expected = File("same.wav", 48000, seed: 2).Samples;
        Assert.Equal(expected.Select(sample => sample / 2147483648f).Take(960), TakeShared(480));
    }

    [Theory]
    [InlineData(ExclusiveDenial.InUse)]
    [InlineData(ExclusiveDenial.Refused)]
    public async Task When_that_happens_on_the_way_from_shared_mode_a_crossfade_goes_on(ExclusiveDenial why)
    {
        _engine.OutputIsExclusive = false;
        Start(File("1.wav", 48000, frames: 48000).Path);
        await PrepareNextAsync(File("2.wav", 48000, frames: 48000, seed: 2).Path);
        _engine.JoinPrepared(new Crossfade(TimeSpan.FromSeconds(0.5), TimeSpan.Zero));
        TakeShared(24000 + 4800);
        Assert.True(_engine.HasJoined);
        _engine.FollowJoin();
        _capture.Devices = [Denies(why)];

        _engine.OutputIsExclusive = true;
        Assert.Equal(AudioError.None, Reopen());

        Assert.Equal((new AudioFormat(48000, 2), why), (_capture.Format, _engine.ExclusiveDenial));
        Assert.True(_capture.IsOverlapping);
        Assert.InRange(_engine.Position.TotalSeconds, 0.1, 0.12);
        TakeShared(24000);
        Assert.False(_capture.IsOverlapping);
    }

    [Theory]
    [InlineData(ExclusiveDenial.InUse, true)]
    [InlineData(ExclusiveDenial.InUse, false)]
    [InlineData(null, true)]
    [InlineData(null, false)]
    public void A_device_that_shared_mode_does_not_get_either_or_that_fails_in_another_way_is_an_error(ExclusiveDenial? why, bool opens)
    {
        var path = File("1.wav", Cd).Path;
        if (!opens) Start(path);
        _openedAt.Clear();
        _capture.Devices = [_capture.Devices[0], why is { } denial ? Denies(denial, alsoSharedMode: true) : _dac with { FailsToOpen = true }];

        Assert.Equal(AudioError.NoOutputDevice, opens ? _engine.Open(path).Error : Reopen());

        Assert.Equal((default, null), (_capture.Format, _engine.ExclusiveDenial));
        Assert.Equal(why is null ? 1 : opens ? 2 : 5, _openedAt.Count); // when it was Kitara's until now, three more tries
    }

    /// <summary>The device is in use from now on, and free again once it was asked so many times.</summary>
    private void TriesUntilFree(int tries)
    {
        var denied = 0;
        _capture.Devices = [_capture.Devices[0], _dac with
        {
            IsInUse = true,
            Opening = () =>
            {
                if (++denied == tries) _capture.Devices = [_capture.Devices[0], _dac]; // this one is still denied
            },
        }];
    }

    /// <summary>Plays up to where Kitara lets go of the device in the way that is to be tested.</summary>
    private async Task PlayUntilAsync(string how)
    {
        if (how != "rate") return;
        await PrepareNextAsync(File("2.wav", 96000).Path);
        TakeToEnd();
        _output.Listen = () => Drain(48);
    }

    [Theory]
    [InlineData("rate", 1, 10)]
    [InlineData("rate", 3, 200)]
    [InlineData("stop", 1, 10)]
    [InlineData("stop", 3, 200)]
    [InlineData("reopen", 2, 50)]
    public async Task A_device_that_is_in_use_only_for_a_moment_after_it_was_let_go_is_still_had_exclusively(string how, int tries, int waited)
    {
        var path = File("1.wav", Cd).Path;
        Start(path);
        await PlayUntilAsync(how);
        TriesUntilFree(tries);

        var error = how switch
        {
            "rate" => _engine.SwitchToPrepared(),
            "stop" => _engine.Open(path).Error,
            _ => Reopen(),
        };

        Assert.Equal((AudioError.None, null, true), (error, _engine.ExclusiveDenial, _capture.Format.IsExclusive));
        Assert.Equal(TimeSpan.FromMilliseconds(waited), _time.Waited);
    }

    [Fact]
    public void A_device_that_takes_long_to_close_is_still_asked_again()
    {
        var path = File("1.wav", Cd).Path;
        using var engine = new AudioEngine(new SlowToClose(_output, _time), NullLogger<AudioEngine>.Instance, _time) { OutputDevice = _dac.Device, OutputIsExclusive = true };
        Assert.Equal(AudioError.None, engine.Open(path).Error);
        engine.Close();
        TriesUntilFree(1);

        Assert.Equal(AudioError.None, engine.Open(path).Error);

        Assert.Equal((null, true), (engine.ExclusiveDenial, _capture.Format.IsExclusive));
    }

    private sealed class SlowToClose(IAudioOutput inner, InstantTime time) : ForwardingOutput(inner)
    {
        public override void Close()
        {
            time.Advance(TimeSpan.FromMilliseconds(250));
            base.Close();
        }
    }

    [Theory]
    [InlineData("rate")]
    [InlineData("stop")]
    [InlineData("reopen")]
    public async Task One_that_stays_in_use_is_waited_for_once_and_then_plays_in_shared_mode(string how)
    {
        var path = File("1.wav", Cd).Path;
        Start(path);
        await PlayUntilAsync(how);
        TriesUntilFree(int.MaxValue);

        var error = how switch
        {
            "rate" => _engine.SwitchToPrepared(),
            "stop" => _engine.Open(path).Error,
            _ => Reopen(),
        };

        Assert.Equal((AudioError.None, ExclusiveDenial.InUse, new AudioFormat(48000, 2)), (error, _engine.ExclusiveDenial, _capture.Format));
        Assert.Equal(TimeSpan.FromMilliseconds(200), _time.Waited);
        _engine.TryExclusiveAgain();
        _engine.Open(path); // as a command can that opens the output more than once
        Assert.Equal((ExclusiveDenial.InUse, TimeSpan.FromMilliseconds(200)), (_engine.ExclusiveDenial, _time.Waited));
    }

    [Theory]
    [InlineData("first")]
    [InlineData("another")]
    [InlineData("later")]
    [InlineData("refused")]
    public void There_is_no_wait_for_a_device_that_was_not_just_let_go_or_that_refuses(string why)
    {
        var path = File("1.wav", Cd).Path;
        if (why == "another") _engine.OutputDevice = _capture.Devices[0].Device;
        if (why != "first") Start(path);
        _engine.OutputDevice = _dac.Device;
        if (why == "later")
        {
            _engine.Close();
            _time.Advance(TimeSpan.FromMilliseconds(200));
        }

        var before = _time.Waited;
        _capture.Devices = [_capture.Devices[0], Denies(why == "refused" ? ExclusiveDenial.Refused : ExclusiveDenial.InUse)];
        Assert.Equal(AudioError.None, _engine.Open(path).Error);

        Assert.NotNull(_engine.ExclusiveDenial);
        Assert.Equal(before, _time.Waited);
    }

    [Fact]
    public async Task The_wait_is_over_at_once_when_the_engine_is_about_to_close()
    {
        var path = File("1.wav", Cd).Path;
        Start(path);
        TriesUntilFree(int.MaxValue);
        using var waits = new ManualResetEventSlim();
        _time.Holds = waits;

        var opening = Task.Run(() => _engine.Open(path).Error, TestContext.Current.CancellationToken);
        Assert.True(waits.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken));
        Assert.False(opening.IsCompleted);
        _engine.StopWaiting();

        Assert.Equal(AudioError.None, await opening.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken));
        Assert.Equal(ExclusiveDenial.InUse, _engine.ExclusiveDenial); // it was asked no more
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Another_choice_forgets_that_a_device_denied_it(bool isDevice)
    {
        _capture.Devices = [_capture.Devices[0], Denies(ExclusiveDenial.InUse)];
        Start(File("1.wav", Cd).Path);
        Assert.NotNull(_engine.ExclusiveDenial);

        if (isDevice) _engine.OutputDevice = _capture.Devices[0].Device;
        else _engine.OutputIsExclusive = false;

        Assert.Null(_engine.ExclusiveDenial);
    }

    [Theory]
    [InlineData(ExclusiveDenial.InUse, false)]
    [InlineData(ExclusiveDenial.InUse, true)]
    [InlineData(ExclusiveDenial.Refused, false)]
    public void One_that_is_denied_and_not_there_for_shared_mode_counts_as_missing_until_it_is_to_be_tried_again(ExclusiveDenial why, bool whilePlaying)
    {
        var speakers = _capture.Devices[0];
        var path = File("1.wav", Cd, frames: Cd).Path;
        if (whilePlaying)
        {
            _engine.OutputIsExclusive = false;
            Start(path);
            _engine.OutputIsExclusive = true;
        }

        _capture.Devices = [speakers, Denies(why) with { IsNotShared = true }];
        if (whilePlaying) Assert.Equal(AudioError.None, Reopen());
        else Start(path);
        Assert.Equal((speakers, new AudioFormat(48000, 2)), (_capture.OpenDevice, _capture.Format));
        Assert.Equal((_dac.Device, null, false), (_engine.MissingDevice, _engine.ExclusiveDenial, _engine.HasMissingDeviceReturned));

        _capture.Devices = [speakers, _dac with { IsNotShared = true }];
        Start(path); // it is not tried in between
        Assert.Equal((speakers, _dac.Device), (_capture.OpenDevice, _engine.MissingDevice));

        _engine.TryExclusiveAgain();
        Assert.True(_engine.HasMissingDeviceReturned);
        Start(path);
        Assert.Equal((new AudioFormat(Cd, 2, IsExclusive: true), null), (_capture.Format, _engine.MissingDevice));
    }

    [Fact]
    public void A_missing_device_says_only_that()
    {
        _capture.Devices = [_capture.Devices[0], Denies(ExclusiveDenial.InUse)];
        Start(File("1.wav", Cd).Path);
        _capture.Devices = [_capture.Devices[0]];

        Assert.Equal(AudioError.None, Reopen());

        Assert.Equal((_dac.Device, null), (_engine.MissingDevice, _engine.ExclusiveDenial));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_sound_goes_on_at_the_same_position_when_the_mode_changes(bool toExclusive)
    {
        var (path, samples) = File("noise.wav", Cd, frames: 2 * Cd);
        _engine.OutputIsExclusive = !toExclusive;
        Start(path);
        if (toExclusive) TakeShared(24000);
        else Take(22050);
        var before = _engine.Position;

        _engine.OutputIsExclusive = toExclusive;
        Assert.Equal(AudioError.None, Reopen());

        Assert.Equal(new AudioFormat(toExclusive ? Cd : 48000, 2, toExclusive), _capture.Format);
        Assert.InRange(_engine.Position - before, TimeSpan.Zero, TimeSpan.FromMilliseconds(20));
        if (!toExclusive) return;
        var frame = (int)Math.Round(_engine.Position.TotalSeconds * Cd);
        _heard.Clear();
        TakeToEnd();
        Assert.Equal(samples.Length - (frame * 2), _heard.Count);
        const int ramp = Cd / 200; // the sound comes back over 5 ms
        AssertHeard(ramp + 1, samples[((frame + ramp + 1) * 2)..]);
    }

    private float[] TakeShared(int frames)
    {
        var taken = new float[frames * 2];
        var deadline = DateTime.UtcNow.AddSeconds(20);
        for (var at = 0; at < frames;)
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out");
            var got = _capture.Drain(taken.AsSpan(at * 2, Math.Min(480, frames - at) * 2));
            at += got;
            if (got == 0) Thread.Sleep(1);
        }

        return taken;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_file_that_waits_to_follow_still_does_when_the_mode_changes(bool toExclusive)
    {
        var (first, second) = (File("1.wav", Cd, frames: Cd), File("2.wav", 96000, seed: 2));
        _engine.OutputIsExclusive = !toExclusive;
        Start(first.Path);
        await PrepareNextAsync(second.Path);
        if (toExclusive) _engine.JoinPrepared();
        Assert.Equal(!toExclusive, !_engine.CanJoinPrepared);

        _engine.OutputIsExclusive = toExclusive;
        Assert.Equal(AudioError.None, Reopen());

        Assert.Equal(!toExclusive, _engine.CanJoinPrepared);
        if (toExclusive)
        {
            TakeToEnd();
            Assert.Equal(AudioError.None, _engine.SwitchToPrepared());
            var start = _heard.Count / 2;
            _engine.Play();
            TakeToEnd(2);
            AssertHeard(start, second.Samples);
        }
        else
        {
            _engine.JoinPrepared();
            var deadline = DateTime.UtcNow.AddSeconds(20);
            while (!_engine.HasJoined)
            {
                Assert.True(DateTime.UtcNow < deadline, "timed out");
                if (_capture.Drain(new float[960]) == 0) Thread.Sleep(1);
            }

            _engine.FollowJoin();
        }
    }

    [Theory]
    [InlineData("default")] // nobody has chosen a device
    [InlineData("missing")] // the default one plays in its place
    [InlineData("system")] // which doesn't offer it
    public void Shared_mode_is_used_where_exclusive_mode_cannot_be(string why)
    {
        if (why == "default") _engine.OutputDevice = null;
        if (why == "missing") _capture.Devices = [_capture.Devices[0]];
        if (why == "system") _capture.ActAsSystemWithoutExclusive();

        Start(File("1.wav", Cd).Path);

        Assert.Equal(new AudioFormat(48000, 2), _capture.Format);
    }
}
