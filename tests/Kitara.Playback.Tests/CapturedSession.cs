using Kitara.Audio;
using Kitara.Audio.Tests;
using Kitara.Library;
using Kitara.RandomPlayback;

namespace Kitara.Playback.Tests;

/// <summary>
/// Random commands on the capture output. The clock is the sound taken from it, so a slow computer changes nothing: before anything that depends on Kitara having
/// come so far, this waits for it. Now and then it also listens to which file is heard, and to the place in it.
/// </summary>
internal sealed class CapturedSession : RandomSession
{
    private const double Window = 0.1; // of the sound that is listened to

    private readonly CaptureAudioOutput _capture;
    private readonly ListenedOutput _output;
    private readonly AudioEngine _engine;
    private readonly WatchedEngine _watched;
    private readonly IReadOnlyList<TestTrack> _tracks;
    private readonly List<(float Left, float Right)> _heard = []; // the last of it
    private int _heardRate;
    private double _takenByDevice; // while a command ran: what is heard as the output falls silent to move to another device

    public CapturedSession(int seed, IReadOnlyList<TestTrack> tracks, ILibrary library) : this(seed, tracks, library, new CaptureAudioOutput()) { }

    private CapturedSession(int seed, IReadOnlyList<TestTrack> tracks, ILibrary library, CaptureAudioOutput capture) : base(seed, tracks, new Plugs(capture))
    {
        (_tracks, _capture) = (tracks, capture);
        _output = new ListenedOutput(capture);
        _engine = new AudioEngine(_output, Errors.For<AudioEngine>());
        _watched = new WatchedEngine(_engine, _output);
        Player = new Player(_watched, Errors.For<Player>());
        _engine.FadedOut += (_, _) => _watched.HasFadedOut(); // after the player, which has it in its queue by then
        NowPlaying = new NowPlaying(Player, library, Errors.For<NowPlaying>(), new Random(seed));
        _output.Listen = () =>
        {
            var got = Drain(48);
            if (got > 0) _takenByDevice += got / (double)_capture.Format.SampleRate;
            return got;
        };
    }

    protected override double Tolerance => 0.02;

    protected override double Margin => 0.02;

    /// <summary>How often the sound itself was checked.</summary>
    public int Listened { get; private set; }

    /// <summary>How many Entries started by themselves.</summary>
    public int Joins => Player.Current.JoinCount;

    protected override Expected? ExpectedNow() => Expected;

    protected override string? FindDifference(Expected expected)
    {
        if (!expected.IsOpen) return null; // it may still fade out
        var (open, wished) = (_capture.Format == default ? null : _capture.OpenDevice, expected.DeviceInUse(DefaultDevice));
        return open == wished ? null : $"the output is open on {open?.Device.Name ?? "no device"}, not {wished?.Device.Name ?? "any"}";
    }

    protected override void Given()
    {
        var taken = _takenByDevice;
        _takenByDevice = 0;
        var expected = Expected.Clone();
        if (expected.Pass(taken, taken, Margin / 4)) Expected = expected;
        else TakeUntilCertain(0.1, taken); // it fell silent just as another Entry was to start
    }

    /// <summary>Takes so much sound, or as much more as it takes until it is certain which Entry plays.</summary>
    /// <param name="taken">What was taken before that isn't in <see cref="RandomSession.Expected"/> yet.</param>
    /// <returns>How much it was.</returns>
    private double TakeUntilCertain(double step, double taken = 0)
    {
        WaitForNext(step + taken);
        var expected = Expected.Clone();
        while (!expected.Pass(taken + step, taken + step, Margin)) (step, expected) = (step + 0.1, Expected.Clone());
        Take(step);
        Expected = expected;
        return step;
    }

    /// <summary>If the next Entry starts within so many seconds, waits until it can.</summary>
    private void WaitForNext(double seconds)
    {
        if (Expected.MustBeReady(seconds) is not { } path) return;
        WaitUntil(() => _watched.CanFollow == path && _output.LeftIn(1 - _output.PlayingDeck) >= _capture.Format.SampleRate / 10,
            () => $"{Path.GetFileName(path)} isn't made ready to follow, but {Path.GetFileName(_watched.CanFollow) ?? "nothing"}");
    }

    protected override void GoOn(double seconds)
    {
        while (seconds > 0)
        {
            var step = Math.Min(seconds, 0.5);
            WaitForNext(step);
            seconds -= TakeUntilCertain(Math.Max(step, Expected.UntilPastEnd(step, Margin))); // a short one ends within what is unknown of its start
            Listen();
        }
    }

    /// <summary>Takes so much sound. When nothing is to play it takes what still fades out.</summary>
    private void Take(double seconds)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var isPlaying = Expected.State == PlayerState.Playing;
        while (seconds > 1e-9)
        {
            var rate = _capture.Format.SampleRate;
            if (isPlaying) SpinWait.SpinUntil(() => HasPlenty(rate / 10), 1000);
            // The next file starts once the one before the open one is cut: that takes 5 ms of sound, and then the player's thread. No device is so fast that much is heard before that.
            var isCutting = _watched.IsCutting;
            var got = rate == 0 ? 0 : Drain(Math.Clamp((int)Math.Round(seconds * rate), 1, isCutting ? rate / 1000 : rate / 50));
            if (isCutting) SpinWait.SpinUntil(() => !_watched.IsCutting, 200);
            if (got > 0)
            {
                seconds -= got / (double)rate;
                clock.Restart();
                continue;
            }

            if (!isPlaying && (rate == 0 || _capture.IsFadedOut))
            {
                SpinWait.SpinUntil(() => !_watched.IsFading, 1000);
                Settle(LastCommand); // what follows the fade is done
                return;
            }

            if (isPlaying && !Player.Current.IsPlayingOrPaused && NowPlaying.Current.State == PlayerState.Stopped) return; // the list came to its end
            if (clock.Elapsed > Limit) throw new PlaybackFault($"No sound came for {Limit.TotalSeconds} s after {LastCommand}. The player: {Player.Current}; Now Playing: {NowPlaying.Current.State}", isHang: false);
            Thread.Sleep(1);
        }
    }

    /// <summary>
    /// What is heard has so much to go on with, and so has what was asked to start beside it now. The output waits for that, and the time until then isn't to be sound
    /// that no device would have taken so fast.
    /// </summary>
    private bool HasPlenty(int frames)
    {
        var playing = _output.PlayingDeck;
        return _output.HasFrames(frames) && (_watched.StartsBeside != playing || _output.LeftIn(1 - playing) >= frames);
    }

    private int Drain(int frames)
    {
        var format = _capture.Format;
        if (format.Channels == 0) return 0;
        int got;
        if (format.IsExclusive)
        {
            var buffer = new int[frames * 2];
            got = _capture.Drain(buffer);
            for (var i = 0; i < got; i++) _heard.Add(((float)(buffer[i * 2] / 2147483648.0), (float)(buffer[(i * 2) + 1] / 2147483648.0)));
        }
        else
        {
            var buffer = new float[frames * 2];
            got = _capture.Drain(buffer);
            for (var i = 0; i < got; i++) _heard.Add((buffer[i * 2], buffer[(i * 2) + 1]));
        }

        if (_heardRate != format.SampleRate) _heard.RemoveRange(0, _heard.Count - got);
        _heardRate = format.SampleRate;
        if (_heard.Count > 2 * format.SampleRate) _heard.RemoveRange(0, _heard.Count - format.SampleRate);
        return got;
    }

    /// <summary>When one file is heard alone, its pitches say which it is, and where in it that is.</summary>
    private void Listen()
    {
        var frames = (int)(Window * _heardRate);
        if (Expected.Heard(Window) is not var (track, low, high) || _heard.Count < frames) return;
        var rate = _capture.Format is { IsExclusive: true, SampleRate: var exclusive } ? exclusive : (int?)null;
        if (rate != Expected.ExclusiveRate) throw new PlaybackFault($"After {LastCommand} the device runs at {rate?.ToString() ?? "its own rate"}, not {Expected.ExclusiveRate?.ToString() ?? "its own"}.", isHang: false);
        var last = _heard[^frames..];
        var left = Loudest([.. last.Select(frame => frame.Left)], [.. _tracks.Select(each => each.Pitch)]);
        var right = Loudest([.. last.Select(frame => frame.Right)], [.. Enumerable.Range(0, 80).Select(TestTrack.PitchOf)]);
        Listened++;
        if (left < 0 || right < 0) throw new PlaybackFault($"After {LastCommand} {track.Name} should be heard, but it is silent.", isHang: false);
        if (_tracks[left] != track) throw new PlaybackFault($"After {LastCommand} {_tracks[left].Name} is heard, not {track.Name}.", isHang: false);
        var (from, to) = (right * TestTrack.Slot, (right + 1) * TestTrack.Slot);
        if (to < low - Window - Tolerance || from > high + Tolerance) throw new PlaybackFault($"After {LastCommand} {track.Name} is heard at {from} to {to} s, not at {low:0.000} to {high:0.000} s.", isHang: false);
    }

    /// <summary>Which of the pitches is the loudest, by the Goertzel algorithm; -1 when none is heard.</summary>
    private int Loudest(float[] samples, double[] pitches)
    {
        var (loudest, most) = (-1, 1e-6 * samples.Length * samples.Length);
        for (var i = 0; i < pitches.Length; i++)
        {
            var factor = 2 * Math.Cos(2 * Math.PI * pitches[i] / _heardRate);
            double before = 0, beforeThat = 0;
            foreach (var sample in samples) (before, beforeThat) = (sample + (factor * before) - beforeThat, before);
            var power = (before * before) + (beforeThat * beforeThat) - (factor * before * beforeThat);
            if (power > most) (loudest, most) = (i, power);
        }

        return loudest;
    }

    private static void WaitUntil(Func<bool> until, Func<string> otherwise)
    {
        if (!SpinWait.SpinUntil(until, Limit)) throw new PlaybackFault($"{otherwise()}, for {Limit.TotalSeconds} s.", isHang: false);
    }

    public override void Dispose()
    {
        NowPlaying.Dispose();
        Player.Dispose();
        _engine.Dispose();
        _capture.Dispose();
    }

    private sealed class Plugs(CaptureAudioOutput capture) : IDevices
    {
        public IAudioOutput Output => capture;

        public IReadOnlyList<CaptureDevice> Present { set => capture.Devices = value; }

        public void MakeDefault(CaptureDevice device) => capture.SimulateDefaultDevice(device);

        public void Unplug(CaptureDevice device, CaptureDevice? nextDefault) => capture.SimulateUnplugged(device, nextDefault);
    }

    /// <summary>Knows which file can follow by itself.</summary>
    private sealed class WatchedEngine(IAudioEngine inner, IAudioOutput output) : ForwardingEngine(inner)
    {
        private string? _prepared;
        private volatile string? _canFollow;
        private volatile int _followsDeck;

        public string? CanFollow => output.PlayingDeck == _followsDeck ? _canFollow : null; // else it does already

        /// <summary>What was asked to fade out hasn't, or that hasn't been told yet.</summary>
        public bool IsFading { get; private set; }

        /// <summary>The file before the open one falls silent, to make room for another that is to start.</summary>
        public bool IsCutting { get; private set; }

        public void HasFadedOut() => IsFading = false;

        public override Task EndCrossfadeAsync()
        {
            var ended = base.EndCrossfadeAsync();
            IsCutting = !ended.IsCompleted;
            return ended;
        }

        public override void CrossfadeToPrepared(Crossfade crossfade)
        {
            StartsBeside = output.PlayingDeck;
            base.CrossfadeToPrepared(crossfade);
            IsCutting = false;
        }

        /// <summary>The deck of the file beside which another was asked to start at once. It has started when another deck plays.</summary>
        public int? StartsBeside
        {
            get => field == output.PlayingDeck ? field : field = null;
            private set;
        }

        public override void FadeOut(TimeSpan length)
        {
            IsFading = true;
            base.FadeOut(length);
            IsCutting = false; // it starts after that instead
        }

        public override void Close()
        {
            IsCutting = IsFading = false;
            base.Close();
        }

        public override Task<AudioOpenResult> PrepareNextAsync(string path, IFileEqualiser? equaliser)
        {
            (_prepared, _canFollow) = (path, null);
            return base.PrepareNextAsync(path, equaliser);
        }

        public override void DropPrepared()
        {
            _canFollow = null;
            base.DropPrepared();
        }

        public override bool HoldJoin()
        {
            _canFollow = null;
            StartsBeside = null;
            return base.HoldJoin();
        }

        public override void JoinPrepared(Crossfade? crossfade)
        {
            base.JoinPrepared(crossfade);
            _followsDeck = output.PlayingDeck;
            _canFollow = _prepared;
        }
    }
}
