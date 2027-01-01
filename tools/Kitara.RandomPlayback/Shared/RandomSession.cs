using System.Diagnostics;
using System.Globalization;
using Kitara.Audio;
using Kitara.Playback;

namespace Kitara.RandomPlayback;

/// <summary>Kitara did something else than expected, or nothing at all.</summary>
/// <param name="isHang">It didn't come back from a command, so it can't be closed either.</param>
internal sealed class PlaybackFault(string message, bool isHang) : Exception(message)
{
    public bool IsHang { get; } = isHang;
}

/// <summary>
/// Nobody can say what to expect: a command took so long that time went on more than the model allows for, or the start of an <b>Entry</b> stays too near to tell which one plays.
/// That says nothing about Kitara, but playback has to be started anew to compare it again.
/// </summary>
internal sealed class CannotCompareException(string message) : Exception(message);

/// <summary>
/// Gives random commands to Now Playing, over the real Library, player and Audio engine, and compares what it says after each of them with what is <see cref="Expected"/>.
/// How playback goes on between them is for the one that derives from this: as fast as it is taken, or in real time.
/// </summary>
internal abstract class RandomSession : IDisposable
{
    /// <summary>How long Kitara may take for one command, or to say what is expected of it. A hang is found by that, so it is far longer than a busy computer needs.</summary>
    protected static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    private const int MostEntries = 30;

    private readonly int _seed;
    private readonly IReadOnlyList<TestTrack> _tracks;
    private readonly IDevices _devices;
    private readonly Queue<string> _log = [];
    private int _step;
    private int _hangsFor; // so many commands more
    private string? _difference; // when it could last be compared
    private (int Starts, PlayingEntry? Playing) _agreed; // on what plays

    /// <param name="note">Told what Kitara logs beside exceptions, some of which is expected: a file is damaged, or there is no device.</param>
    protected RandomSession(int seed, IReadOnlyList<TestTrack> tracks, IDevices devices, Action<string>? note = null)
    {
        (_seed, _tracks, _devices, Errors) = (seed, tracks, devices, new ErrorLog(note));
        devices.Present = [PretendedDevices.Speakers, PretendedDevices.Monitor, .. PretendedDevices.ToChoose];
    }

    /// <summary>What is given the commands. Set by the one that derives from this, before the first of them.</summary>
    protected NowPlaying NowPlaying { get; init; } = null!;

    protected Player Player { get; init; } = null!;

    protected Expected Expected { get; set; } = new();

    /// <summary>How much Now Playing's position may be off in seconds, beside what isn't known of it.</summary>
    protected abstract double Tolerance { get; }

    /// <summary>How near the start of an Entry nobody can say which one plays.</summary>
    protected abstract double Margin { get; }

    /// <summary>What was done so far, the last commands of it.</summary>
    protected string Log => string.Join(Environment.NewLine, _log);

    /// <summary>The last command, for what happens beside it.</summary>
    public string LastCommand { get; private set; } = "nothing yet";

    protected CommandKind LastKind { get; private set; }

    public int Step => _step;

    // ------------------------------------------------------------------ for the one that derives from this

    /// <summary>What is expected at this moment; null when the start of another Entry is too near to say.</summary>
    protected abstract Expected? ExpectedNow();

    /// <summary>What the output does that isn't as expected, as far as that is known; null when nothing is.</summary>
    protected virtual string? FindDifference(Expected expected) => null;

    /// <summary>The system's default device now.</summary>
    protected CaptureDevice DefaultDevice { get; private set; } = PretendedDevices.Speakers;

    /// <summary>All was as expected, with Now Playing at this position.</summary>
    protected virtual void Agreed(Expected now, double position) => Expected = now;

    /// <summary>A command is about to be chosen: <see cref="Expected"/> has to be about now.</summary>
    protected virtual void CatchUp() { }

    /// <summary>What was expected wasn't so yet, and is compared again after this.</summary>
    protected virtual void BeforeNextLook() { }

    /// <summary>What went wrong inside Kitara, which only its log tells: that goes there.</summary>
    protected ErrorLog Errors { get; }

    /// <summary>How long a change of the device may take, in which no other Entry is to start.</summary>
    protected virtual double ToOpenDevice => 0.05;

    /// <summary>Has no disk give anything any more, or has them back; false when this can't.</summary>
    protected virtual bool LetHang(bool hangs) => false;

    /// <summary>A device takes what sound there is for so long, while the disks hang.</summary>
    protected virtual void GoOnWithoutDisks(double seconds) { }

    /// <summary>What can be expected without knowing what is on the disks, or on which device they will find the output.</summary>
    private static bool CanHangIn(CommandKind kind) => StartsToHangIn(kind) || kind is CommandKind.Play or CommandKind.Pause or CommandKind.PlayOrPause or CommandKind.Stop
        or CommandKind.Remove or CommandKind.Move or CommandKind.Repeat or CommandKind.StopAfter or CommandKind.Volume or CommandKind.SmoothFades
        or CommandKind.Device or CommandKind.FixedRate;

    /// <summary>It asks something of the disk.</summary>
    private static bool StartsToHangIn(CommandKind kind) => kind is CommandKind.PlayEntry or CommandKind.Next or CommandKind.Previous or CommandKind.Seek or CommandKind.SeekNearEnd;

    private static bool IsTransport(CommandKind kind) => kind <= CommandKind.SeekNearEnd;

    protected static bool OpensDevice(CommandKind kind) =>
        kind is CommandKind.Device or CommandKind.FixedRate or CommandKind.Unplug or CommandKind.OtherDefault or CommandKind.UnplugDefault;

    /// <summary><see cref="LastCommand"/> is given next.</summary>
    protected virtual void Giving() { }

    /// <summary>Waits until Kitara has been told what the last command did to a device: only then may something else be asked for, or nobody knows which came first.</summary>
    protected virtual void AwaitEvents() { }

    /// <summary>The last command has been given, and all that it asks for has been done.</summary>
    protected virtual void Given() { }

    /// <summary>Playback goes on for at least so long, and until it is certain which Entry plays then.</summary>
    protected abstract void GoOn(double seconds);

    // ------------------------------------------------------------------ the commands

    public void Run(IEnumerable<Command> commands)
    {
        foreach (var command in commands)
        {
            _step++;
            try
            {
                if (_hangsFor > 0 && !(CanHangIn(command.Kind) && IsKnownWithoutDisks(command))) ComeBack();
                if (Prepare(command) is not { } prepared) continue;
                var (what, act) = prepared;
                if (_hangsFor == 0 && command.Hangs > 0 && StartsToHangIn(command.Kind) && IsKnownWithoutDisks(command) && LetHang(true)) _hangsFor = command.Hangs;
                (LastCommand, LastKind) = (_hangsFor > 0 ? $"{what} while the disks hang" : what, command.Kind);
                Note($"{_step}: {LastCommand}, {command.Seconds.ToString("0.###", CultureInfo.InvariantCulture)} s");
                Giving();
                var starts = Expected.Starts;
                act();
                if (_hangsFor > 0)
                {
                    HangOn(command.Seconds, asksDisk: Expected.Starts != starts || command.Kind is CommandKind.Seek or CommandKind.SeekNearEnd);
                    continue;
                }

                AwaitEvents();
                Settle($"'{what}'");
                Given();
                Check();
                // A device that comes, goes or takes another's place is told on another thread: the output has moved by now, but what was to start may still have to start again.
                Settle($"'{what}'");
                Given();
                if (command.Seconds > 0)
                {
                    GoOn(command.Seconds);
                    Check();
                }

                if (Logged is { } logged) throw new PlaybackFault(logged, isHang: false);
            }
            catch (Exception exception)
            {
                throw Explain(exception);
            }
        }
    }

    /// <summary>The last command was given while the disks hang: it is done all the same, as far as can be seen, and nothing is heard of what it asks for.</summary>
    private void HangOn(double seconds, bool asksDisk)
    {
        Settle($"'{LastCommand}'");
        Expected.HangOn(asksDisk);
        Check();
        if (Expected.Waits)
        {
            GoOnWithoutDisks(Math.Clamp(seconds, 0.02, 1)); // what was still to fade is over then: if the disks came back in that very moment, what they give would be heard in it
            Check();
        }

        if (--_hangsFor == 0 || !Expected.Waits) ComeBack();
    }

    private bool IsKnownWithoutDisks(Command command)
    {
        var chosen = command.Kind == CommandKind.PlayEntry && Expected.Entries.Count > 0 ? Pick(Expected.Entries, command.A) : null;
        if (command.Kind == CommandKind.PlayEntry && chosen is null) return false;
        return Expected.IsOnPresentDevice && Expected.IsKnownWithoutDisks(command.Kind, chosen, Expected.Playing is null ? 0 : PlaceOf(command, Expected.Playing.Track));
    }

    /// <summary>Where a seek goes, in seconds.</summary>
    private static double PlaceOf(Command command, TestTrack track) =>
        command.Kind == CommandKind.Seek ? command.A * (track.PlaysFor - 0.7) : Math.Max(0, track.PlaysFor - 0.7 - (command.A * 4));

    private void ComeBack()
    {
        _hangsFor = 0;
        LetHang(false);
        LastCommand = $"{LastCommand}, now that they are back,";
        Settle(LastCommand);
        Expected.ComeBack();
        Given();
        Check();
        if (Logged is { } logged) throw new PlaybackFault(logged, isHang: false);
    }

    /// <summary>What Kitara logged that it shouldn't have, if anything.</summary>
    private string? Logged => Errors.First is { } error ? $"After {LastCommand} Kitara logged {error}" : null;

    /// <summary>The same with all that is known of it. What couldn't be compared is a fault all the same when Kitara logged an exception, or was seen to be wrong just before.</summary>
    private Exception Explain(Exception exception)
    {
        var where = $"Seed {_seed}, step {_step}. Expected: {Expected}{Environment.NewLine}The last commands:{Environment.NewLine}{Log}";
        if (exception is CannotCompareException)
        {
            var wrong = _difference is null ? null : $"After {LastCommand} {_difference}, and then it couldn't be compared any more";
            return Logged is null && wrong is null ? new CannotCompareException(Lines(exception.Message, where)) : new PlaybackFault(Lines(Logged, wrong, exception.Message, where), isHang: false);
        }

        var fault = exception as PlaybackFault ?? new PlaybackFault($"After {LastCommand} came an unexpected {exception}", isHang: false);
        return new PlaybackFault(Lines(fault.Message, Logged, where), fault.IsHang);

        static string Lines(params IEnumerable<string?> lines) => string.Join(Environment.NewLine, lines.OfType<string>().Distinct());
    }

    /// <summary>
    /// After a fault: stops, empties the list and sets everything as it is in a new Now Playing, so the next commands can be compared again. The first of them has to be to play something.
    /// It stays the same Now Playing and player, so what they keep for good is still seen to grow.
    /// </summary>
    /// <exception cref="PlaybackFault">Even that isn't done as expected.</exception>
    public void StartAnew()
    {
        LastCommand = "starting anew";
        _hangsFor = 0;
        LetHang(false);
        Errors.Forget(); // first, so what is logged from here on is found after the next command
        _difference = null;
        AwaitEvents();
        NowPlaying.Stop();
        NowPlaying.SetRepeat(RepeatMode.Off);
        NowPlaying.SetVolume(1);
        NowPlaying.SetEqualiser(null);
        NowPlaying.SetCrossfade(null);
        NowPlaying.SetSmoothFades(true);
        NowPlaying.SetBufferLength(TimeSpan.FromSeconds(1));
        _devices.Present = [PretendedDevices.Speakers, PretendedDevices.Monitor, .. PretendedDevices.ToChoose];
        NowPlaying.SetOutputDevice(null);
        foreach (var track in _tracks.Where(track => track.Fate == TrackFate.Moving && !File.Exists(track.Path))) track.Move(isAway: false);
        Settle("stopping");
        Thread.Sleep(2000); // the last fade is over, and so is what a lost device leads to
        NowPlaying.Remove([.. NowPlaying.Current.Entries.Select(entry => entry.Id)]);
        Settle("emptying the list");
        _agreed = default;
        Expected = ExpectedAnew();
        Check();
    }

    /// <summary>What is expected of a Now Playing that nothing was asked of yet.</summary>
    protected virtual Expected ExpectedAnew() => new();

    private void Note(string line)
    {
        _log.Enqueue(line);
        if (_log.Count > 40) _log.Dequeue();
    }

    /// <summary>Waits until Now Playing and the player have done all that was asked of them.</summary>
    protected void Settle(string after)
    {
        Wait(NowPlaying.QueueLastAsync([]), "Now Playing");
        Wait(Player.HoldNextAsync(), "The player");
        Wait(NowPlaying.QueueLastAsync([]), "Now Playing"); // which lets the next Entry start again

        void Wait(Task task, string who)
        {
            if (!task.Wait(Limit)) throw new PlaybackFault($"{who} hangs: {after} wasn't done within {Limit.TotalSeconds} s. The player: {Player.Current}", isHang: true);
        }
    }

    /// <summary>Waits until Now Playing says what is expected. It says some of it a moment later than it is so: a position every 100 ms, and a lost device once that is known.</summary>
    protected void Check()
    {
        var clock = Stopwatch.StartNew();
        string? difference = null;
        while (clock.Elapsed < Limit)
        {
            if (IsAsExpected(ref difference)) return;
            Thread.Sleep(2);
            BeforeNextLook();
        }

        if (difference is null) throw new CannotCompareException($"After {LastCommand} nobody can say what plays, for {Limit.TotalSeconds} s. The player: {Player.Current}");
        throw new PlaybackFault($"After {LastCommand} {difference}, for {Limit.TotalSeconds} s. The player: {Player.Current}", isHang: false);
    }

    /// <summary>Compares what Now Playing says at this moment. What is expected is known better from then on, if that is so.</summary>
    /// <param name="difference">What isn't as expected; unchanged when nobody can say at this moment.</param>
    protected bool IsAsExpected(ref string? difference)
    {
        var now = NowPlaying.Current;
        if (ExpectedNow() is not { } expected) return false;
        difference = expected.FindDifference(now, Tolerance) ?? FindDifference(expected);
        if (expected.Starts > _agreed.Starts && now.Playing is not null && ReferenceEquals(now.Playing, _agreed.Playing)) difference ??= $"{expected.Playing} hasn't started again";
        _difference = difference;
        if (difference is not null) return false;
        _agreed = (expected.Starts, now.Playing);
        Agreed(expected, now.Position.TotalSeconds);
        return true;
    }

    /// <summary>Has the playing Entry get past its end, or the start of the next in a crossfade, if that is as near as this.</summary>
    /// <returns>False when it is that near again and again: a Track that starts over may be too short for it.</returns>
    private bool KeepFromEnd(double seconds)
    {
        for (var round = 0; Expected.UntilPastEnd(seconds, Margin) is > 0 and var until; round++)
        {
            if (round == 10) return false;
            GoOn(until + (round * 0.1)); // else it could be at the same place of a short Track each time
            Check();
        }

        return true;
    }

    /// <summary>What a command is now, or null when it can't be given: what it says, and what gives it and then expects what it leads to.</summary>
    private (string What, Action Act)? Prepare(Command command)
    {
        var near = command.Kind is CommandKind.Pause or CommandKind.PlayOrPause ? Expected.FadeOfPause + 0.1 : OpensDevice(command.Kind) ? ToOpenDevice : 0.05;
        if (_hangsFor == 0 && !IsTransport(command.Kind) && Expected.UntilSilentNearEnd(Margin) is > 0 and var fades)
        {
            GoOn(fades);
            Check();
        }

        if (_hangsFor == 0 && command.Kind is CommandKind.Play or CommandKind.PlayOrPause && Expected.UntilStillNearEnd(Margin) is > 0 and var rest)
        {
            GoOn(rest);
            Check();
        }

        int starts;
        if (_hangsFor > 0) CatchUp(); // and nothing ends meanwhile
        else do
        {
            if (!KeepFromEnd(near)) return null;
            starts = Expected.Starts;
            CatchUp();
            if (Expected.Starts != starts) Check(); // this thread was late, and Now Playing may not know of the next Entry yet
        }
        while (Expected.Starts != starts || Expected.UntilPastEnd(near, Margin) > 0);

        var (a, b) = (command.A, command.B);
        var expected = Expected;
        var entries = expected.Entries;
        var isOpen = expected.State is PlayerState.Playing or PlayerState.Paused;
        ExpectedEntry? any = entries.Count == 0 ? null : Pick(entries, a);
        switch (command.Kind)
        {
            case CommandKind.PlayNow:
                var count = 6 + (int)(b * 10);
                var random = new Random((int)(a * int.MaxValue));
                TestTrack[] list = [.. Enumerable.Range(0, count).Select(_ => _tracks[random.Next(_tracks.Count)])];
                var start = (int)(command.C * count);
                return ($"play {Names(list)} from {start + 1}", () =>
                {
                    Do(NowPlaying.PlayNowAsync([.. list.Select(track => track.Id)], start));
                    expected.PlayNow(list, start);
                });
            case CommandKind.PlayEntry when any is not null:
                return ($"play Entry {entries.IndexOf(any) + 1}, {any}", () =>
                {
                    NowPlaying.PlayEntry(any.Id!.Value);
                    expected.PlayEntry(any);
                });
            case CommandKind.Next: return ("next", () => { NowPlaying.Next(); expected.SkipToNext(); });
            case CommandKind.Previous when expected.Restarts(Margin + Tolerance + 0.1) is not null:
                return ("previous", () => { NowPlaying.Previous(); expected.SkipToPrevious(); });
            case CommandKind.Play: return ("play", () => { NowPlaying.Play(); expected.Play(); });
            case CommandKind.Pause: return ("pause", () => { NowPlaying.Pause(); expected.Pause(); });
            case CommandKind.PlayOrPause:
                return ("play or pause", () =>
                {
                    NowPlaying.TogglePlayPause();
                    if (expected.State == PlayerState.Playing) expected.Pause();
                    else expected.Play();
                });
            case CommandKind.Stop: return ("stop", () => { NowPlaying.Stop(); expected.Stop(); });
            case CommandKind.Seek when isOpen: return Seek(PlaceOf(command, expected.Playing!.Track));
            case CommandKind.SeekNearEnd when isOpen: return Seek(PlaceOf(command, expected.Playing!.Track));
            case CommandKind.QueueNext when entries.Count < MostEntries:
                TestTrack[] next = b < 0.7 ? [Pick(_tracks, a)] : [Pick(_tracks, a), Pick(_tracks, command.C)];
                return ($"queue {Names(next)} next", () => { Do(NowPlaying.QueueNextAsync([.. next.Select(track => track.Id)])); expected.QueueNext(next); });
            case CommandKind.QueueLast when entries.Count < MostEntries:
                var last = Pick(_tracks, a);
                return ($"queue {last.Name} last", () => { Do(NowPlaying.QueueLastAsync([last.Id])); expected.QueueLast([last]); });
            case CommandKind.Remove when entries.Count > 4:
                ExpectedEntry[] taken = [.. new[] { Pick(entries, a), Pick(entries, b) }.Distinct().Where(entry => entry != expected.Playing)];
                return taken.Length == 0 ? null : Remove(taken);
            case CommandKind.RemovePlaying when entries.Count > 4 && isOpen: return Remove([expected.Playing!]);
            case CommandKind.Move when expected.Queued.Count == 0 && entries.Count > 2:
                ExpectedEntry? after = b < 0.1 ? null : Pick(entries, b);
                if (after == any) return null;
                return ($"move Entry {entries.IndexOf(any!) + 1}, {any}, to after {(after is null ? 0 : entries.IndexOf(after) + 1)}", () =>
                {
                    NowPlaying.Move([any!.Id!.Value], after?.Id);
                    expected.Move(any, after);
                });
            case CommandKind.Repeat:
                var repeat = (RepeatMode)(int)(a * 3);
                return ($"repeat {repeat}", () => { NowPlaying.SetRepeat(repeat); expected.Repeat = repeat; });
            case CommandKind.StopAfter when isOpen: return ("stop after this one", () => { NowPlaying.ToggleStopAfterCurrent(); expected.ToggleStopAfterCurrent(); });
            case CommandKind.MoveFile when _tracks.Single(track => track.Fate == TrackFate.Moving) is var moving && expected.CanMoveFile(moving):
                return ($"move the file of {moving.Name}", () => moving.Move(expected.MoveFile(moving)));
            case CommandKind.Volume:
                var gain = 0.2 + (0.8 * a);
                return ($"volume {gain:0.00}", () => { NowPlaying.SetVolume(gain); expected.Volume = gain; });
            case CommandKind.Equaliser: return Equaliser(a, b, command.C);
            case CommandKind.Crossfade:
                var crossfade = a < 0.3 ? null : new CrossfadeSettings(TimeSpan.FromSeconds(1 + (int)(b * Expected.LongestCrossfade)), TimeSpan.FromSeconds(Math.Round(command.C, 1)), ExceptAlbums: true, WhenSkipping: a > 0.6);
                return (crossfade is null ? "crossfade off" : $"crossfade {crossfade.Period.TotalSeconds} s, {crossfade.FadeIn.TotalSeconds} s, when skipping: {crossfade.WhenSkipping}", () =>
                {
                    NowPlaying.SetCrossfade(crossfade);
                    expected.Crossfade = crossfade;
                });
            case CommandKind.SmoothFades:
                return ($"smooth fades {a < 0.6}", () => { NowPlaying.SetSmoothFades(a < 0.6); expected.HasSmoothFades = a < 0.6; });
            case CommandKind.Buffer:
                var length = TimeSpan.FromSeconds(a < 0.4 ? 1 : 2 + (int)(b * 29));
                return ($"buffer {length.TotalSeconds} s", () => { NowPlaying.SetBufferLength(length); expected.ReadAhead = length.TotalSeconds; });
            case CommandKind.Device:
                var device = a < 0.25 ? null : Pick(PretendedDevices.ToChoose, b);
                return Choose(device, isExclusive: device is not null && command.C < 0.6, expected.FixedRate);
            case CommandKind.FixedRate:
                return Choose(expected.Chosen, expected.IsExclusive, a < 0.3 ? null : new FixedRate(b < 0.3 ? 44100 : b < 0.7 ? 48000 : 96000, OnlyFromHigher: command.C < 0.5));
            case CommandKind.Unplug:
                // Mostly the one that plays, as the others make no difference.
                var gone = b < 0.8 && expected.Chosen is { } chosen ? chosen : Pick(PretendedDevices.ToChoose, a);
                if (!expected.IsPluggedIn(gone)) return null;
                return ($"unplug {gone.Device.Name}", () => { _devices.Unplug(gone, null); expected.Unplug(gone); });
            case CommandKind.PlugIn when PretendedDevices.ToChoose.FirstOrDefault(each => !expected.IsPluggedIn(each)) is { } back && expected.CanPlugIn(back):
                return ($"plug in {back.Device.Name}", () =>
                {
                    expected.PlugIn(back);
                    _devices.Present = AllPresent();
                });
            case CommandKind.OtherDefault: return ($"the default device is {OtherDefault.Device.Name}", () => { _devices.MakeDefault(TakeOtherDefault()); expected.ChangeDefault(isLost: false); });
            case CommandKind.UnplugDefault when expected.CanLoseDefault:
                return ($"unplug the default device, {OtherDefault.Device.Name} takes its place", () =>
                {
                    var before = DefaultDevice;
                    _devices.Unplug(before, TakeOtherDefault());
                    expected.ChangeDefault(isLost: true);
                    _devices.Present = AllPresent(); // it is there again, but not the default one
                });
            default: return null;
        }

        (string, Action) Seek(double seconds)
        {
            var place = TimeSpan.FromSeconds(Math.Round(seconds, 3));
            return ($"seek to {place.TotalSeconds}", () => { NowPlaying.Seek(place); expected.Seek(place.TotalSeconds); });
        }

        (string, Action) Remove(ExpectedEntry[] taken)
        {
            EntryId[] ids = [.. taken.Select(entry => entry.Id!.Value)];
            return ($"remove {string.Join(" and ", taken.Select(entry => $"Entry {entries.IndexOf(entry) + 1}, {entry}"))}", () => { NowPlaying.Remove(ids); expected.Remove(taken); });
        }

        (string, Action) Choose(CaptureDevice? device, bool isExclusive, FixedRate? rate) =>
            ($"use {device?.Device.Name ?? "the default device"}{(isExclusive ? " exclusively" : "")}{(rate is { } at ? $" at {at.SampleRate}{(at.OnlyFromHigher ? " from higher rates" : "")}" : "")}", () =>
            {
                NowPlaying.SetOutputDevice(device?.Device, isExclusive, rate);
                expected.ChooseDevice(device, isExclusive, rate);
            });
    }

    private CaptureDevice OtherDefault => DefaultDevice == PretendedDevices.Speakers ? PretendedDevices.Monitor : PretendedDevices.Speakers;

    private CaptureDevice TakeOtherDefault() => DefaultDevice = OtherDefault;

    private IReadOnlyList<CaptureDevice> AllPresent() =>
        [PretendedDevices.Speakers, PretendedDevices.Monitor, .. PretendedDevices.ToChoose.Where(Expected.IsPluggedIn)];

    private (string, Action)? Equaliser(double a, double b, double c)
    {
        if (a < 0.2) return ("equaliser off", () => { NowPlaying.SetEqualiser(null); Expected.Curve = _ => 1; });
        if (a < 0.35) return ("the playing Track has the chosen curve", NowPlaying.UseChosenCurve);
        if (a < 0.6)
        {
            return ("equaliser by genre", () =>
            {
                NowPlaying.SetEqualiser(new EqualiserChoice(null, [.. GenreLevels.Select(each => new EqualiserPreset(each.Key, OnlyPreAmp(each.Value)))]));
                Expected.Curve = track => FactorOf(GenreLevels.GetValueOrDefault(track.Genre));
            });
        }

        if (b < 0.3)
        {
            var level = -Math.Round(c * 12, 1);
            return ($"equaliser with only {level} dB", () =>
            {
                NowPlaying.SetEqualiser(new EqualiserChoice(OnlyPreAmp(level), EqualiserPresets.BuiltIn));
                Expected.Curve = _ => FactorOf(level);
            });
        }

        var gains = new double[b < 0.65 ? 10 : 15];
        var random = new Random((int)(c * int.MaxValue));
        for (var i = 0; i < gains.Length; i++) gains[i] = Math.Round((random.NextDouble() * 20) - 10, 1);
        return ($"equaliser with {gains.Length} bands", () =>
        {
            NowPlaying.SetEqualiser(new EqualiserChoice(new EqualiserCurve(-3, gains), EqualiserPresets.BuiltIn));
            Expected.Curve = _ => null;
        });
    }

    /// <summary>The presets by genre, in dB. They change every pitch alike, so what is heard says which one a Track has. Pop has none, and stays as it is.</summary>
    private static readonly Dictionary<string, double> GenreLevels = new() { ["Rock"] = -4, ["Jazz"] = -12, ["Classical"] = -8 };

    private static EqualiserCurve OnlyPreAmp(double level) => new(level, new double[10]);

    private static double FactorOf(double level) => Math.Pow(10, level / 20);

    private static T Pick<T>(IReadOnlyList<T> from, double at) => from[(int)(at * from.Count)];

    private static string Names(IEnumerable<TestTrack> tracks) => string.Concat(tracks.Select(track => track.Name));

    /// <summary>Waits for a command that says when it is done.</summary>
    private void Do(Task command)
    {
        if (!command.Wait(Limit)) throw new PlaybackFault($"Now Playing hangs: '{LastCommand}' wasn't done within {Limit.TotalSeconds} s. The player: {Player.Current}", isHang: true);
    }

    public abstract void Dispose();
}
