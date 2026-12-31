using System.Diagnostics;
using Kitara.Audio;
using Kitara.Library;
using Kitara.Playback;

namespace Kitara.RandomPlayback;

/// <summary>Random commands in real time on the null output. Time goes on by itself here, so what is expected is what a clock says, give or take what the commands themselves take.</summary>
internal sealed class RealTimeSession : RandomSession
{
    private const double UsualLateness = 0.3; // of opening a file or a device

    private readonly NullDevices _devices;
    private readonly AudioEngine _engine;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Action<double> _reportUnderrun;
    private readonly Func<bool> _isToStop;
    private (double First, double Last) _asOf; // when Expected was so
    private double _comparedAt, _underrun;

    /// <param name="reportUnderrun">Told how many seconds of silence were heard where sound should have been.</param>
    /// <param name="isToStop">Ends a wait between two commands early.</param>
    public RealTimeSession(int seed, IReadOnlyList<TestTrack> tracks, ILibrary library, Action<double> reportUnderrun, Func<bool> isToStop)
        : this(seed, tracks, library, new NullDevices(), reportUnderrun, isToStop) { }

    private RealTimeSession(int seed, IReadOnlyList<TestTrack> tracks, ILibrary library, NullDevices devices, Action<double> reportUnderrun, Func<bool> isToStop) : base(seed, tracks, devices)
    {
        (_devices, _reportUnderrun, _isToStop) = (devices, reportUnderrun, isToStop);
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
        HearUnderrun();
        _comparedAt = _clock.Elapsed.TotalSeconds;
        var now = Expected.Clone();
        return now.Pass(_comparedAt - _asOf.Last, _comparedAt - _asOf.First, Margin) ? now : null;
    }

    private void HearUnderrun()
    {
        var underrun = _devices.Underrun;
        if (underrun <= _underrun) return;
        _reportUnderrun(underrun - _underrun);
        Expected.FallBehind(underrun - _underrun);
        _underrun = underrun;
    }

    protected override void Agreed(Expected now, double position)
    {
        base.Agreed(now, position);
        now.Sharpen(position, Tolerance);
        _asOf = (_comparedAt, _comparedAt);
    }

    protected override void CatchUp()
    {
        Expected? now;
        while ((now = ExpectedNow()) is null) Thread.Sleep(20);
        Expected = now;
        _asOf = (_comparedAt, _comparedAt);
    }

    protected override void Given() => _asOf.Last = _clock.Elapsed.TotalSeconds;

    protected override void GoOn(double seconds)
    {
        var until = _clock.Elapsed.TotalSeconds + seconds;
        while (!_isToStop() && until - _clock.Elapsed.TotalSeconds is > 0 and var left)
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
