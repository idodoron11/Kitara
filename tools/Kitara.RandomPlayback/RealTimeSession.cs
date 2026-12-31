using System.Diagnostics;
using Kitara.Audio;
using Kitara.Library;
using Kitara.Playback;

namespace Kitara.RandomPlayback;

/// <summary>Random commands in real time on the null output. Time goes on by itself here, so what is expected is what a clock says, give or take what the commands themselves take.</summary>
internal sealed class RealTimeSession : RandomSession
{
    private const double UsualLateness = 0.3; // of opening a file or a device
    private const double LeastGap = 0.002; // that counts, in seconds; where one file follows another at once there is none at all
    private const double TooLate = 1; // a file asked for so shortly before it is to start need not be ready

    private readonly NullDevices _devices;
    private readonly AudioEngine _engine;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Report _report;
    private (double First, double Last) _asOf; // when Expected was so
    private double _comparedAt, _underrun, _givenAt;
    private (int Opening, double Seconds, int Starts)? _silent; // when it was last heard to play, if nothing was asked for since

    public RealTimeSession(int seed, IReadOnlyList<TestTrack> tracks, ILibrary library, Report report) : this(seed, tracks, library, new NullDevices(), report) { }

    private RealTimeSession(int seed, IReadOnlyList<TestTrack> tracks, ILibrary library, NullDevices devices, Report report)
        : base(seed, tracks, devices, line => report.Write($"Kitara logged: {line}"))
    {
        (_devices, _report) = (devices, report);
        _engine = new AudioEngine(devices, Errors.For<AudioEngine>());
        Player = new Player(_engine, Errors.For<Player>());
        NowPlaying = new NowPlaying(Player, library, Errors.For<NowPlaying>(), new Random(seed));
        Expected = new Expected { Lateness = UsualLateness };
    }

    /// <summary>A position is raised every 100 ms, and a device takes its sound in blocks.</summary>
    protected override double Tolerance => 0.25;

    protected override double Margin => 0.3;

    protected override Expected? ExpectedNow()
    {
        _report.IsAlive();
        HearUnderrun();
        _comparedAt = _clock.Elapsed.TotalSeconds;
        var now = Expected.Clone();
        return now.Pass(_comparedAt - _asOf.Last, _comparedAt - _asOf.First, Margin) ? now : null;
    }

    private void HearUnderrun()
    {
        var underrun = _devices.Underrun;
        if (underrun <= _underrun) return;
        _report.Underrun(underrun - _underrun);
        Expected.FallBehind(underrun - _underrun);
        _underrun = underrun;
    }

    protected override void Agreed(Expected now, double position)
    {
        base.Agreed(now, position);
        now.Sharpen(position, Tolerance);
        _asOf = (_comparedAt, _comparedAt);
        HearGap();
    }

    /// <summary>
    /// Finds silence between two files, which the output doesn't count as an underrun. While it plays and nothing is asked of it there must be none, unless the device is opened
    /// anew, for another rate or because the default one is another now.
    /// </summary>
    private void HearGap()
    {
        if (!Expected.IsSounding)
        {
            _silent = null;
            return;
        }

        var (now, starts) = (_devices.Silent, Expected.Starts);
        if (_silent is { } before && before.Opening == now.Opening)
        {
            if (now.Seconds - before.Seconds > LeastGap)
            {
                Thread.Sleep(300); // until all of it is over, or the device is opened: it falls silent before that too
                now = _devices.Silent;
            }

            if (before.Opening == now.Opening)
            {
                var gap = now.Seconds - before.Seconds;
                if (gap < -LeastGap - 0.01) throw new PlaybackFault($"The silence of the null output can't be told: {gap:0.000} s more of it.", isHang: false);
                if (starts != before.Starts) _report.Joined();
                if (gap > LeastGap)
                {
                    _report.Gap(gap, counts: starts == before.Starts || _comparedAt - Expected.Position.High - _givenAt > TooLate,
                        $"Expected: {Expected}{Environment.NewLine}The player: {Player.Current}{Environment.NewLine}The last commands:{Environment.NewLine}{Log}");
                    Expected.FallBehind(gap);
                }
            }
        }

        _silent = (now.Opening, now.Seconds, starts);
    }

    protected override void CatchUp()
    {
        Expected? now;
        var since = _clock.Elapsed;
        while ((now = ExpectedNow()) is null)
        {
            if (_clock.Elapsed - since > Limit) throw new PlaybackFault($"After {LastCommand} nobody can say what plays, for {Limit.TotalSeconds} s.", isHang: false);
            Thread.Sleep(20);
        }

        Expected = now;
        _asOf = (_comparedAt, _comparedAt);
        _silent = null;
    }

    protected override void Given() => _givenAt = _asOf.Last = _clock.Elapsed.TotalSeconds;

    protected override void GoOn(double seconds)
    {
        var until = _clock.Elapsed.TotalSeconds + seconds;
        while (!_report.IsOver && until - _clock.Elapsed.TotalSeconds is > 0 and var left)
        {
            Thread.Sleep(TimeSpan.FromSeconds(Math.Min(left, 0.25)));
            string? difference = null;
            IsAsExpected(ref difference); // of a short Track that starts over and over, too little would else be known in the end; what is wrong stays so until the check
        }
    }

    public override void Dispose()
    {
        NowPlaying.Dispose();
        Player.Dispose();
        _engine.Dispose();
        _devices.Dispose();
    }
}
