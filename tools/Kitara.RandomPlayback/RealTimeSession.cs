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
    private const double Undisturbed = 1; // for so long after a command silence can be what was asked for, and a file asked for so late need not be ready
    private const double TooSlow = UsualLateness, TooSlowForDevice = 0.45; // for a command while something plays. Kitara waits 0.2 s and more for a device that is in use
    private const double LongestSilence = 3; // of an Entry that plays: a lost default device takes 2 at most

    private readonly NullDevices _devices;
    private readonly AudioEngine _engine;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Report _report;
    private (double First, double Last) _asOf; // when Expected was so
    private double _comparedAt, _underrun, _givenAt, _played, _soundAt;
    private double _late; // how long the playing Entry was silent since the last command was done
    private double _withoutSound, _missing; // all the time so far in which no sound was taken, and what came to it since
    private (int? Opening, double Seconds) _silent; // all the silence so far, as it was just before _comparedAt
    private (int? Opening, double Seconds)? _heard; // the same, one look earlier
    private (int? Opening, double Seconds, int Starts)? _steady; // the same, when sound was last known to go on without a break
    private bool _wasStopped; // as the last command was given: then it doesn't matter when that took effect
    private bool _isBroken; // there was silence since, and whether it is over, or the device is being opened, isn't known yet

    public RealTimeSession(int seed, IReadOnlyList<TestTrack> tracks, ILibrary library, Report report) : this(seed, tracks, library, new NullDevices(), report) { }

    private RealTimeSession(int seed, IReadOnlyList<TestTrack> tracks, ILibrary library, NullDevices devices, Report report)
        : base(seed, tracks, devices, line => report.Write($"Kitara logged: {line}"))
    {
        (_devices, _report) = (devices, report);
        _engine = new AudioEngine(devices, Errors.For<AudioEngine>());
        Player = new Player(_engine, Errors.For<Player>());
        NowPlaying = new NowPlaying(Player, library, Errors.For<NowPlaying>(), new Random(seed));
        Expected = ExpectedAnew();
    }

    protected override Expected ExpectedAnew()
    {
        var now = _clock.Elapsed.TotalSeconds;
        (_asOf, _givenAt, _missing) = ((now, now), now, 0);
        _withoutSound = now - _devices.Played;
        (_heard, _steady, _isBroken) = (null, null, false);
        return new Expected { Lateness = UsualLateness };
    }

    /// <summary>A position is raised every 100 ms, and a device takes its sound in blocks.</summary>
    protected override double Tolerance => 0.25;

    protected override double Margin => 0.3;

    protected override double ToOpenDevice => 0.3;

    protected override Expected? ExpectedNow()
    {
        _report.IsAlive();
        HearUnderrun();
        _silent = _devices.Silent; // before the clock: what is expected to play then has played all the time until this
        _comparedAt = _clock.Elapsed.TotalSeconds;
        FollowSound();
        var now = Expected.Clone();
        if (!now.Pass(_comparedAt - _asOf.Last, _comparedAt - _asOf.First, Margin)) return null;
        if (now.State == PlayerState.Playing) now.FallBehind(_missing);
        return now;
    }

    private void HearUnderrun()
    {
        var underrun = _devices.Underrun;
        if (underrun <= _underrun) return;
        _report.Underrun(underrun - _underrun);
        _underrun = underrun;
    }

    /// <summary>
    /// An Entry goes on by the sound that is taken, which can't be more than the time that has passed, but less: a file or a device may take long to open. That is only known once it is
    /// certain what plays: at the end of the list there is no sound either.
    /// </summary>
    private void FollowSound()
    {
        var played = _devices.Played;
        if (played > _played) _soundAt = _comparedAt;
        _played = played;
        _missing = _comparedAt - played - _withoutSound is > 0.03 and var missing ? missing : 0; // less is only that a device takes its sound in blocks
    }

    private void Take(Expected now)
    {
        Expected = now;
        _asOf = (_comparedAt, _comparedAt);
        if (now.State == PlayerState.Playing && _missing > 0) _report.Late(_late += _missing);
        _withoutSound += _missing;
        _missing = 0;
    }

    protected override void Agreed(Expected now, double position)
    {
        Take(now);
        now.Sharpen(position, Tolerance);
        if (now.State == PlayerState.Playing && _comparedAt - Math.Max(_soundAt, _givenAt) > LongestSilence)
            throw new PlaybackFault($"It plays, but nothing is heard for {LongestSilence} s after {LastCommand}. The player: {Player.Current}", isHang: false);
        HearGap();
    }

    /// <summary>
    /// Finds silence between two files, which the output doesn't count as an underrun. It is only looked for from when sound goes on without a break, with the last command long over, until
    /// it does so again, on a device that wasn't opened in between: a file at another rate and another default device need that.
    /// </summary>
    private void HearGap()
    {
        var before = _heard;
        _isBroken = false;
        if (!Expected.IsSounding || _silent.Opening is null || _comparedAt - _givenAt < Undisturbed)
        {
            (_heard, _steady) = (null, null);
            return;
        }

        _heard = _silent;
        if (_steady?.Opening != _silent.Opening) _steady = null;
        if (before is not { } earlier || earlier.Opening != _silent.Opening || Math.Abs(_silent.Seconds - earlier.Seconds) > LeastGap)
        {
            _isBroken = _steady is { } was && _silent.Seconds - was.Seconds > LeastGap;
            return;
        }

        var starts = Expected.Starts;
        if (_steady is { } since)
        {
            var gap = _silent.Seconds - since.Seconds;
            if (gap < -LeastGap - 0.01) throw new PlaybackFault($"The silence of the null output can't be told: {gap:0.000} s more of it.", isHang: false);
            if (starts != since.Starts) _report.Joined();
            if (gap > LeastGap && SilenceThatStays() - since.Seconds is var stays && stays <= LeastGap)
            {
                _report.Write($"No silence: {gap * 1000:0.0} ms more were read, but {stays * 1000:0.0} ms a moment later. The device's thread was held up between its two counts.");
                _silent.Seconds = since.Seconds + stays;
                _heard = _silent;
            }
            else if (gap > LeastGap)
            {
                _report.Gap(gap, $"Expected: {Expected}{Environment.NewLine}The player: {Player.Current}{Environment.NewLine}The last commands:{Environment.NewLine}{Log}");
            }
        }

        _steady = (_silent.Opening, _silent.Seconds, starts);
    }

    /// <summary>The lowest of what is read in the next 0.1 s. A device whose thread is held up right after it has counted a block shows that block as silence until it goes on; real silence never goes away.</summary>
    private double SilenceThatStays()
    {
        var least = _silent.Seconds;
        for (var i = 0; i < 10; i++)
        {
            Thread.Sleep(10);
            var (opening, seconds) = _devices.Silent;
            if (opening == _silent.Opening) least = Math.Min(least, seconds);
        }

        return least;
    }

    protected override void CatchUp()
    {
        Expected? now;
        var since = _clock.Elapsed;
        while ((now = ExpectedNow()) is null)
        {
            if (_clock.Elapsed - since > Limit) throw new CannotCompareException($"After {LastCommand} nobody can say what plays, for {Limit.TotalSeconds} s.");
            Thread.Sleep(20);
        }

        Take(now);
    }

    protected override void Giving()
    {
        _report.Now(LastCommand);
        _wasStopped = !Expected.IsOpen;
        _late = 0;
        (_heard, _steady, _isBroken) = (null, null, false);
    }

    protected override void AwaitEvents()
    {
        if (!_devices.Told.Wait(Limit)) throw new PlaybackFault($"Kitara hangs as it is told of '{LastCommand}'.", isHang: true);
    }

    protected override void Given()
    {
        _givenAt = _clock.Elapsed.TotalSeconds;
        var took = _givenAt - _asOf.First;
        if (!_wasStopped && took > (OpensDevice(LastKind) ? TooSlowForDevice : TooSlow)) throw new CannotCompareException($"{LastCommand} took {took:0.00} s");
        _asOf.Last = _givenAt;
        _withoutSound = Math.Max(_withoutSound, _givenAt - _devices.Played); // what was silent until now isn't about what plays now
    }

    protected override void GoOn(double seconds)
    {
        var until = _clock.Elapsed.TotalSeconds + seconds;
        var isKnown = true;
        while (!_report.IsOver && until - _clock.Elapsed.TotalSeconds is var left && (left > 0 || (_isBroken && left > -LongestSilence)))
        {
            Thread.Sleep(TimeSpan.FromSeconds(Math.Min(left > 0 ? left : 0.25, isKnown ? 0.25 : 0.02))); // the moment in which a short Track can be told may be short too
            string? difference = null;
            isKnown = IsAsExpected(ref difference) || difference is not null; // of a short Track that starts over and over, too little would else be known in the end; what is wrong stays so until the check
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
