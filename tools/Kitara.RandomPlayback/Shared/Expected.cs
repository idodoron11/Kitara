using Kitara.Audio;
using Kitara.Playback;

namespace Kitara.RandomPlayback;

/// <summary>An <b>Entry</b> that is expected in the list.</summary>
internal sealed class ExpectedEntry(TestTrack track)
{
    public TestTrack Track { get; } = track;

    /// <summary>What Now Playing calls it; known once it has been seen, and never another from then on.</summary>
    public EntryId? Id { get; set; }

    public override string ToString() => Track.Name.ToString();
}

/// <summary>
/// What a user expects after the commands so far: the list, the playing <b>Entry</b>, whether it plays, and where in it. It is worked out from what the documentation of
/// <see cref="INowPlaying"/> promises and from the time that has passed, and never asks Kitara. A position is a range, since some fades take a time that depends
/// on the level when they began.
/// </summary>
internal sealed class Expected
{
    /// <summary>The ramp of everything that is done at once.</summary>
    private const double Cut = 0.012;

    /// <summary>The longest that the sound takes to rise from silence.</summary>
    private const double LevelIsFullAfter = 0.3;

    /// <summary>How long before a <b>Track</b> ends the next one is opened. A crossfade needs a Track that much longer than its period.</summary>
    private const double Lead = 3.5;

    /// <summary>Once a device has played for so long, the loss of the one before is over.</summary>
    private const double SteadyAfter = 1.5;

    /// <summary>The longest crossfade that is asked for, in seconds.</summary>
    public const int LongestCrossfade = 3;

    private const double RestartAfter = 20, RestartAfterWithRepeatOne = 1;

    public List<ExpectedEntry> Entries { get; private set; } = [];

    public List<ExpectedEntry> Queued { get; private set; } = [];

    private int _queuedSinceStart;
    private HashSet<ExpectedEntry> _onceQueued = [];
    private HashSet<char> _away = [];

    public ExpectedEntry? Playing { get; private set; }

    public PlayerState State { get; private set; } = PlayerState.NoFile;

    public RepeatMode Repeat { get; set; }

    public ExpectedEntry? StopAfter { get; private set; }

    private bool _playGoesOn; // after a stop at the end of an Entry: Play starts what follows

    public bool IsOpen => State is PlayerState.Playing or PlayerState.Paused;

    /// <summary>Where the playing Entry is, in seconds, at least and at most.</summary>
    public (double Low, double High) Position { get; private set; }

    /// <summary>What to add to <see cref="Position"/> for the lateness of a clock. 0 when the sound itself is the clock.</summary>
    public double Lateness { get; init; }

    private (double Low, double High) _delay; // until the first sound of the playing Entry, or of the place sought
    private TestTrack? _before; // what is heard until then, when the user asked for another while it played
    private (double Low, double High) _fade; // how much of the playing Entry is still heard in the fade out of a pause
    private double _fadeBefore; // how long at most the Entry before is still heard after a pause that came before the playing one had begun
    private double _pausedAtLeast; // the lowest position once that fade is over
    private double _oldFade; // how long at most another Entry is heard after a stop, also when a pause and a seek of the next one follow
    private bool _oldFadesInFull; // that stopped because what was asked for can't play: the next start waits for its fade, and doesn't cut it as after a stop by the user
    private double _atFullLevel; // how long it plays since it last rose from silence

    /// <summary>
    /// The disks hang since the playing Entry was started or sought, so nothing of it is heard before they are back. All that is asked of it holds all the same.
    /// </summary>
    public bool Waits { get; private set; }

    /// <summary>The disks hung while the last command was given.</summary>
    /// <param name="asksDisk">It asked for something that only they can give.</param>
    public void HangOn(bool asksDisk)
    {
        Waits = IsOpen && (Waits || asksDisk);
        if (!Waits) return;
        Overlap = 0; // nobody knows when the file comes, so it starts after a fade
        _atFullLevel = 0;
        if (State == PlayerState.Playing)
        {
            _delay = (0, Math.Max(_delay.High, FadeOfPause + Cut)); // the sound taken meanwhile may have been in that or not
            return;
        }

        // A pause has nothing of it to fade out, so it is where it was sought.
        _oldFade = Math.Max(_oldFade, _fade.High);
        _fade = (0, 0);
    }

    /// <summary>The disks are back.</summary>
    public void ComeBack()
    {
        _mayBeClosed = Waits && State == PlayerState.Paused;
        _wasLate = Waits;
        Waits = false;
    }

    private bool _wasLate; // the playing Entry, for its disk
    private bool _mayBeClosed; // a file that was late for a pause is opened by Play, with its output. Nobody is told which it was

    /// <summary>The output isn't open.</summary>
    /// <returns>Whether that can be.</returns>
    public bool SeeClosed()
    {
        if (_mayBeClosed) _hasOutput = false;
        return !_hasOutput;
    }

    /// <summary>
    /// Whether what this leads to can be said before the disks are back. Not when a file is tried that only fails as it is opened, nor for a place at the very end.
    /// </summary>
    /// <param name="chosen">For <see cref="CommandKind.PlayEntry"/>.</param>
    /// <param name="place">For a seek.</param>
    public bool IsKnownWithoutDisks(CommandKind kind, ExpectedEntry? chosen, double place)
    {
        if (kind is CommandKind.Seek or CommandKind.SeekNearEnd) return Playing is null || place < Playing.Track.PlaysFor - 0.2;
        var tried = kind switch
        {
            CommandKind.PlayEntry => From(chosen!),
            CommandKind.Next => Repeat == RepeatMode.All ? Upcoming.Union(Entries) : Upcoming,
            CommandKind.Previous => Entries.Take(PlayingIndex).Reverse(),
            _ => [],
        };
        return !tried.TakeWhile(entry => !CanPlay(entry.Track)).Any(entry => entry.Track.Fate == TrackFate.Overwritten);
    }

    /// <summary>What is tried, in order, when the user chooses this one.</summary>
    private IEnumerable<ExpectedEntry> From(ExpectedEntry entry)
    {
        var order = (Upcoming.Contains(entry) ? Upcoming : Entries).SkipWhile(other => other != entry);
        return Repeat == RepeatMode.All ? order.Union(Entries) : order;
    }

    /// <summary>What is to be heard is a file, without a pause: whatever silence there is, is none of what was asked for.</summary>
    public bool IsSounding => State == PlayerState.Playing && _delay.High == 0;

    /// <summary>How long another Entry is heard beside the playing one, at most.</summary>
    public double Overlap { get; private set; }

    public CrossfadeSettings? Crossfade { get; set; }

    public bool HasSmoothFades { get; set; } = true;

    /// <summary>Its volume, from 0 to 1.</summary>
    public double Volume { get; set; } = 1;

    /// <summary>How loud the equaliser makes a Track, as a factor; null where that depends on the pitch. The factor is 1 while it is off.</summary>
    public Func<TestTrack, double?> Curve { get; set; } = _ => 1;

    /// <summary>How loud the playing Entry is, beside how loud its file is; null when that isn't known.</summary>
    public double? Level => Playing is null ? null : Volume * Curve(Playing.Track);

    /// <summary>How far ahead its file is read, in seconds.</summary>
    public double ReadAhead { get; set; } = 1;

    /// <summary>How much of the playing Entry has to be read ahead now, at least; 0 when that isn't sure.</summary>
    public double LeastReadAhead => State == PlayerState.Playing && Overlap == 0 && _delay.High == 0 ? Math.Max(0, Math.Min(ReadAhead, Playing!.Track.PlaysFor - Position.High) - 0.1) : 0;

    /// <summary>How long something is still heard at most though nothing plays.</summary>
    public double FadesFor => State == PlayerState.Paused ? Math.Max(_fade.High, Math.Max(_oldFade, _fadeBefore)) : State == PlayerState.Playing ? double.PositiveInfinity : _oldFade;

    // The output.
    public CaptureDevice? Chosen { get; private set; }

    public bool IsExclusive { get; private set; }

    public FixedRate? FixedRate { get; private set; }

    private HashSet<CaptureDevice> _unplugged = [];
    private bool _hasOutput; // playback has a device: from a start to the stop, but not once that was lost
    private bool _isOnChosen;
    private bool _saysDevice; // that it isn't as chosen: what is chosen in a pause is only told once it plays
    private bool _toldMissing; // when it was paused: that isn't told anew in a pause
    private double? _sinceLoss; // how long ago the default device was lost, until it has played for long enough since
    private string? _lost; // the device whose loss paused playback

    public Expected Clone()
    {
        var clone = (Expected)MemberwiseClone();
        (clone.Entries, clone.Queued, clone._onceQueued) = ([.. Entries], [.. Queued], [.. _onceQueued]);
        (clone._away, clone._unplugged) = ([.. _away], [.. _unplugged]);
        return clone;
    }

    // ------------------------------------------------------------------ what follows

    private bool CanPlay(TestTrack track) => track.Fate is TrackFate.Whole or TrackFate.CutShort || (track.Fate == TrackFate.Moving && !_away.Contains(track.Name));

    /// <summary>The Entries after the playing one in the order they play: the queue, then the list after the last queued one.</summary>
    private IEnumerable<ExpectedEntry> Upcoming => Queued.Count == 0
        ? Entries.Skip(PlayingIndex + 1)
        : Queued.Concat(Entries.Skip(Entries.IndexOf(Queued[^1]) + 1).Where(entry => entry != Playing && !Queued.Contains(entry)));

    private int PlayingIndex => Playing is null ? -1 : Entries.IndexOf(Playing);

    /// <summary>What a skip tries, in order.</summary>
    private IEnumerable<ExpectedEntry> Following => Round(Upcoming);

    private IEnumerable<ExpectedEntry> Round(IEnumerable<ExpectedEntry> first)
    {
        foreach (var entry in Repeat == RepeatMode.All ? first.Union(Entries) : first)
        {
            yield return entry;
            if (entry == StopAfter) yield break;
        }
    }

    /// <summary>What is tried, in order, when the playing Entry ends.</summary>
    private IEnumerable<ExpectedEntry> AfterEnd =>
        Playing is not null && Playing == StopAfter ? []
        : Repeat == RepeatMode.One && Playing is not null ? Following.Prepend(Playing)
        : Following;

    /// <summary>What starts by itself when the playing Entry ends; null for nothing.</summary>
    public ExpectedEntry? Next => AfterEnd.FirstOrDefault(entry => CanPlay(entry.Track));

    /// <param name="seconds">What is known of the length: of the open file its own, of another what the Library says.</param>
    private static bool IsLongEnough(double seconds, CrossfadeSettings settings) => seconds >= settings.Period.TotalSeconds + Lead;

    /// <summary>The rate that the device runs at for a file, where that isn't always the same.</summary>
    private int RateFor(TestTrack track) =>
        !IsExclusive || !_isOnChosen || Chosen!.IsInUse || Chosen.RefusesExclusive ? 0 : FixedRate?.For(track.SampleRate) ?? track.SampleRate;

    private bool CanJoin(TestTrack next) => CanJoin(Playing!.Track, next);

    private bool CanJoin(TestTrack first, TestTrack next) => RateFor(first) == RateFor(next);

    /// <summary>The seconds of the playing Entry at which the next one starts, or it ends.</summary>
    private (double At, double Overlap) End
    {
        get
        {
            var length = Playing!.Track.PlaysFor;
            if (Crossfade is not { } on || Next is not { } next || !CanJoin(next.Track)) return (length, 0);
            if (!IsLongEnough(length, on) || !IsLongEnough(next.Track.Seconds, on)) return (length, 0);
            var period = on.Period.TotalSeconds;
            return (length - period, period);
        }
    }

    // ------------------------------------------------------------------ time

    /// <summary>What is known to come within so many seconds: the file that Kitara must have ready to follow without a gap, and for how long the two overlap. Null for nothing, or when it needn't.</summary>
    public (string Path, double Overlap)? MustBeReady(double seconds) =>
        State == PlayerState.Playing && Next is { } next && CanJoin(next.Track) && Position.High + seconds >= End.At - 0.05 ? (next.Track.Path, End.Overlap) : null;

    /// <summary>
    /// How long to wait before what follows may be changed: a next Entry that starts in the fade of a pause is the paused one from then on, and a longer crossfade can have it start at once.
    /// 0 when it can't start in that fade, whatever the crossfade is.
    /// </summary>
    public double UntilSilentNearEnd(double margin) =>
        State == PlayerState.Paused && _fade.High > 0 && Position.High + _fade.High + margin > Playing!.Track.PlaysFor - LongestCrossfade ? _fade.High + margin : 0;

    /// <summary>
    /// How long to wait before a paused Entry goes on. Until the fade is over its place isn't known well, and near the end nobody could say whether another has started: of a short Track
    /// that starts over and over, never again.
    /// </summary>
    public double UntilStillNearEnd(double margin) =>
        State == PlayerState.Paused && _fade.High > 0 && Position.High + _fade.High + margin > End.At ? _fade.High + margin : 0;

    /// <summary>How long until it is certain that the next Entry has started, or the playing one ended; 0 when neither will be within so many seconds.</summary>
    public double UntilPastEnd(double seconds, double margin)
    {
        if (State != PlayerState.Playing) return 0;
        var end = End.At;
        if (Position.High + Math.Max(0, seconds - _delay.Low) < end - margin) return 0;
        return Math.Max(0, end - Position.Low) + _delay.High + Lateness + (2 * margin);
    }

    /// <summary>Playback goes on for so long, at least and at most.</summary>
    /// <returns>False when that ends so near the start of another Entry that nobody can say which one plays. Nothing is right then.</returns>
    public bool Pass(double low, double high, double margin)
    {
        _sinceLoss = _atFullLevel > SteadyAfter ? null : _sinceLoss + high;
        while (true)
        {
            if (high <= 0) return true;
            _oldFade = Math.Max(0, _oldFade - low);
            _fadeBefore = Math.Max(0, _fadeBefore - low);
            if (State == PlayerState.Paused)
            {
                Position = (Position.Low, Math.Min(Position.High + Math.Min(high, _fade.High), Playing!.Track.PlaysFor));
                _pausedAtLeast += Math.Min(low, _fade.Low);
                _fade = (Math.Max(0, _fade.Low - high), Math.Max(0, _fade.High - low));
                return true;
            }

            if (State != PlayerState.Playing) return true;
            var (least, most) = (Math.Max(0, low - _delay.High), Math.Max(0, high - _delay.Low));
            _delay = (Math.Max(0, _delay.Low - high), Math.Max(0, _delay.High - low));
            var (end, overlap) = End;
            if (Position.High + most < end - margin)
            {
                Position = (Position.Low + least, Position.High + most);
                Overlap = Math.Max(0, Overlap - least);
                _atFullLevel += least;
                return true;
            }

            var startsLate = Position.Low >= end - margin; // it is past that already, so the next one starts with the next sound
            if (startsLate ? least <= margin : Position.Low + least < end + margin) return false;
            (low, high) = (least - Math.Max(0, end - Position.Low) - Lateness, most - Math.Max(0, end - Position.High));
            low = Math.Max(0, low);
            GoOn(overlap);
        }
    }

    private void GoOn(double overlap)
    {
        var next = Next;
        if (next is null)
        {
            _playGoesOn = StopAfter is not null;
            StopAfter = null;
            StopNow();
            _oldFade = 0;
            return;
        }

        Begin(next, goesBack: false);
        Overlap = overlap;
    }

    // ------------------------------------------------------------------ starts and stops

    private void StopNow()
    {
        State = Playing is null ? PlayerState.NoFile : PlayerState.Stopped;
        _mayBeClosed = false;
        _oldFade = Math.Max(_oldFade, _fade.High);
        Position = _delay = _fade = (0, 0);
        Overlap = 0;
        _hasOutput = false;
        _lost = null;
    }

    /// <summary>How often an Entry started. One that starts again looks like itself.</summary>
    public int Starts { get; private set; }

    /// <summary>It is the playing Entry from here on, at its start.</summary>
    private void Begin(ExpectedEntry entry, bool goesBack)
    {
        Starts++;
        var place = Queued.IndexOf(entry);
        if (entry != Playing)
        {
            // Going back over what was queued queues it again, so it still plays next.
            List<ExpectedEntry> goneBackOver = goesBack ? [.. Entries[(Entries.IndexOf(entry) + 1)..(PlayingIndex + 1)].Where(_onceQueued.Contains)] : [];
            var still = place >= 0 ? Queued[(place + 1)..] : goesBack ? Queued : [];
            Queued = [.. goneBackOver.Except(still), .. still];
            _queuedSinceStart = 0;
        }

        Playing = entry;
        State = PlayerState.Playing;
        _mayBeClosed = _wasLate = false;
        Position = _delay = _fade = (0, 0);
        _atFullLevel = LevelIsFullAfter - 0.02; // a file starts at its level, but is silent until its first sound
        _playGoesOn = false;
        _lost = null;
        Overlap = 0;
        _saysDevice = true;
        if (!_hasOutput) FindDevice();
    }

    private bool IsMissing => _hasOutput && Chosen is not null && !_isOnChosen;

    private void FindDevice()
    {
        _hasOutput = true;
        _isOnChosen = Chosen is not null && !_unplugged.Contains(Chosen);
    }

    /// <summary>Starts the first of these that can play, because the user asks for it.</summary>
    private void Start(IEnumerable<ExpectedEntry> candidates, bool goesBack = false)
    {
        var tried = candidates.ToList();
        if (tried.Count == 0) return;
        var fade = HasSmoothFades ? 0.5 : Cut;
        var isPassedOver = !CanPlay(tried[0].Track);
        if (tried.Find(entry => CanPlay(entry.Track)) is not { } chosen)
        {
            if (State == PlayerState.Playing) (_oldFade, _oldFadesInFull) = (HasSmoothFades ? 0.5 : 0.09, true); // as after a stop: a missing file isn't even tried to open
            StopAfter = null;
            StopNow();
            return;
        }

        var (wasPlaying, wasPaused) = (State == PlayerState.Playing, State == PlayerState.Paused);
        var crossfade = wasPlaying && Crossfade is { WhenSkipping: true } on && IsLongEnough(chosen.Track.Seconds, on) && chosen.Track.Path != Playing!.Track.Path && CanJoin(chosen.Track) ? on : null;
        var isAtLevel = wasPlaying && _delay.High == 0 && _atFullLevel > LevelIsFullAfter && Position.High + fade + 0.1 < Playing!.Track.PlaysFor && !isPassedOver;
        // When what was asked for before hasn't begun and this one stands in for one that can't play, it is heard beside the one before that, if those two can be.
        var before = wasPlaying ? _delay.High > 0 ? _before : Playing!.Track : null;
        var mayCrossfade = wasPlaying && isPassedOver && _delay.High > 0 && before is not null && Crossfade is { WhenSkipping: true } wished && IsLongEnough(chosen.Track.Seconds, wished)
            && CanJoin(before, chosen.Track) != CanJoin(chosen.Track) ? Crossfade : null;
        if (State == PlayerState.Paused && _fade.High == 0) _hasOutput = false; // it is opened again, and looks for its device
        Begin(chosen, goesBack);
        if (!wasPlaying) _delay = (0, Math.Max(wasPaused ? Cut : 0, _oldFadesInFull && _oldFade > 0 ? _oldFade + Cut : Math.Min(_oldFade, Cut)));
        else if (mayCrossfade is not null) _delay = (0, fade + Cut);
        else if (crossfade is null) _delay = (isAtLevel ? fade - Cut : 0, fade + Cut);
        else _delay = (0, isAtLevel ? Cut : fade + Cut);
        Overlap = (mayCrossfade ?? crossfade)?.Period.TotalSeconds ?? 0;
        _before = before;
        _delay.High += Lateness;
        _oldFade = 0;
        _oldFadesInFull = false;
    }

    // ------------------------------------------------------------------ commands

    private void Skip(IEnumerable<ExpectedEntry> candidates, bool goesBack = false)
    {
        StopAfter = null;
        Start(candidates.ToList(), goesBack);
    }

    public void PlayNow(IEnumerable<TestTrack> tracks, int start)
    {
        Entries = [.. tracks.Select(track => new ExpectedEntry(track))];
        Queued = [];
        _onceQueued = [];
        _queuedSinceStart = 0;
        StopAfter = null;
        var candidates = Entries.Skip(start).ToList();
        if (Repeat == RepeatMode.All) candidates = [.. candidates.Union(Entries)];
        if (candidates.Any(entry => CanPlay(entry.Track))) Start(candidates);
        else
        {
            Playing = Entries[start];
            Start(candidates);
        }
    }

    public void PlayEntry(ExpectedEntry entry)
    {
        StopAfter = null;
        Skip(From(entry));
    }

    public void SkipToNext()
    {
        StopAfter = null;
        Skip(Following);
    }

    /// <summary>Whether <see cref="SkipToPrevious"/> starts the playing Entry again; null when that is too close to say.</summary>
    public bool? Restarts(double margin)
    {
        if (State != PlayerState.Playing) return false;
        var limit = Repeat == RepeatMode.One ? RestartAfterWithRepeatOne : RestartAfter;
        return Position.Low > limit + margin ? true : Position.High < limit - margin ? false : null;
    }

    public void SkipToPrevious()
    {
        var restarts = Restarts(0) ?? throw new InvalidOperationException("Too close to say.");
        StopAfter = null;
        Skip(restarts ? Round(Upcoming.Prepend(Playing!)) : Entries.Take(PlayingIndex).Reverse(), goesBack: !restarts);
    }

    public void Play()
    {
        if (State == PlayerState.Playing) return;
        if (State == PlayerState.Paused)
        {
            if (!_hasOutput || _fade.High == 0) FindDevice(); // one that is there again is used from here on
            State = PlayerState.Playing;
            _mayBeClosed = false;
            _saysDevice = true;
            Position = (Math.Max(Position.Low, _pausedAtLeast), Position.High);
            _fade = (0, 0);
            _atFullLevel = 0;
            _lost = null;
            return;
        }

        if (_playGoesOn && Following.Any()) Start(Following);
        else if (Playing is not null) Start(Round(Upcoming.Prepend(Playing)));
        else Start(Following);
    }

    /// <summary>How far the playing Entry must be from its end for a pause to be told from that.</summary>
    public double FadeOfPause => HasSmoothFades ? 0.5 : Cut;

    public void Pause()
    {
        if (State != PlayerState.Playing) return;
        _toldMissing = IsMissing;
        var isAtLevel = _delay.High == 0 && _atFullLevel > LevelIsFullAfter;
        State = PlayerState.Paused;
        _fade = (isAtLevel ? FadeOfPause - Cut : 0, FadeOfPause + Cut + Lateness);
        _pausedAtLeast = Position.Low;
        _mayBeClosed = _wasLate && _delay.High > 0; // it was still being opened
        _fadeBefore = _delay.High; // it began with the length that fades had then
        if (_delay.High > 0) _delay = (0, Math.Max(_delay.High, FadeOfPause + Cut)); // what was about to start begins after that fade now
    }

    public void Stop()
    {
        if (State is PlayerState.Stopped or PlayerState.NoFile)
        {
            StopAfter = null;
            return;
        }

        (_oldFade, _oldFadesInFull) = (HasSmoothFades ? 0.5 : 0.09, false);
        StopAfter = null;
        StopNow();
    }

    public void Seek(double seconds)
    {
        if (State is not (PlayerState.Playing or PlayerState.Paused)) return;
        Position = (seconds, seconds);
        _pausedAtLeast = seconds;
        if (_delay.High > 0) _oldFade = Math.Max(_oldFade, _fade.High); // it hasn't begun: what fades out is the Entry before, and this isn't about that
        _fade = (0, 0);
        Overlap = 0;
        if (State != PlayerState.Playing) return;
        _delay = (0, Math.Max(_delay.High, Cut + Lateness));
        _atFullLevel = 0;
    }

    public void QueueNext(IEnumerable<TestTrack> tracks)
    {
        ExpectedEntry[] added = [.. tracks.Select(track => new ExpectedEntry(track))];
        Entries.InsertRange((_queuedSinceStart == 0 ? PlayingIndex : Entries.IndexOf(Queued[_queuedSinceStart - 1])) + 1, added);
        Queued.InsertRange(_queuedSinceStart, added);
        _queuedSinceStart += added.Length;
        _onceQueued.UnionWith(added);
    }

    public void QueueLast(IEnumerable<TestTrack> tracks) => Entries.AddRange(tracks.Select(track => new ExpectedEntry(track)));

    /// <summary>Takes out some; the playing one only while it plays or is paused.</summary>
    public void Remove(IReadOnlyCollection<ExpectedEntry> taken)
    {
        var removesPlaying = Playing is not null && taken.Contains(Playing);
        if (StopAfter is not null && taken.Contains(StopAfter) && !removesPlaying) StopAfter = null;
        _queuedSinceStart = Queued.Take(_queuedSinceStart).Count(entry => !taken.Contains(entry));
        Queued.RemoveAll(taken.Contains);
        if (!removesPlaying)
        {
            Entries.RemoveAll(taken.Contains);
            return;
        }

        StopAfter = null;
        List<ExpectedEntry> following = [.. Following.Where(entry => !taken.Contains(entry))];
        // Where playback stops now if nothing can start: the nearest one before it that doesn't play later.
        var before = Entries.Take(PlayingIndex).LastOrDefault(entry => !taken.Contains(entry) && !Queued.Contains(entry));
        if (following.Any(entry => CanPlay(entry.Track)))
        {
            var queued = Queued;
            Start(following);
            // Kitara counts that one as the playing Entry already once the removed one is gone, so starting it uses up nothing that is queued: only when what is queued can't play.
            if (Playing == before) Queued = queued;
        }
        else
        {
            if (State == PlayerState.Playing) (_oldFade, _oldFadesInFull) = (HasSmoothFades ? 0.5 : 0.09, following.Count > 0);
            Playing = before;
            StopNow();
        }

        Entries.RemoveAll(taken.Contains);
    }

    /// <summary>Only while nothing is queued: then they play where they are put.</summary>
    public void Move(ExpectedEntry entry, ExpectedEntry? after)
    {
        Entries.Remove(entry);
        Entries.Insert(after is null ? 0 : Entries.IndexOf(after) + 1, entry);
    }

    public void ToggleStopAfterCurrent() => StopAfter = StopAfter is null ? Playing : null;

    /// <summary>Whether taking the moving file away, or putting it back, can't make a difference to what is on its way now.</summary>
    public bool CanMoveFile(TestTrack track) =>
        State != PlayerState.Playing && Playing?.Track != track && _oldFade == 0 && _fade.High == 0
        && AfterEnd.TakeWhile(entry => !CanPlay(entry.Track)).All(entry => entry.Track != track) && Next?.Track != track;

    public bool MoveFile(TestTrack track)
    {
        if (_away.Remove(track.Name)) return false;
        return _away.Add(track.Name);
    }

    // ------------------------------------------------------------------ the output

    public void ChooseDevice(CaptureDevice? device, bool isExclusive, FixedRate? fixedRate)
    {
        FixedRate = fixedRate;
        if (_delay.High > 0) _delay = (0, _delay.High + Cut);
        if (device == Chosen && isExclusive == IsExclusive)
        {
            WaitForFadeInsteadOfCrossfade();
            return;
        }

        (Chosen, IsExclusive) = (device, isExclusive);
        _lost = null;
        _saysDevice = State == PlayerState.Playing;
        _toldMissing = false;
        if (State == PlayerState.Playing || _hasOutput) FindDevice();
        if (State == PlayerState.Playing) _atFullLevel = 0;
        WaitForFadeInsteadOfCrossfade();
    }

    /// <summary>A crossfade that was asked for and hasn't begun can't be when the device runs at another rate for each file now: the new one begins after a fade.</summary>
    private void WaitForFadeInsteadOfCrossfade()
    {
        if (State == PlayerState.Playing && _delay.High > 0 && Overlap > 0 && _before is not null && !CanJoin(_before)) _delay.High += HasSmoothFades ? 0.5 : Cut;
    }

    /// <summary>What the output is open on; null when it is closed, and the default device when that is not the chosen one.</summary>
    public CaptureDevice? DeviceInUse(CaptureDevice defaultDevice) => !_hasOutput ? null : _isOnChosen ? Chosen : defaultDevice;

    /// <summary>The rate at which a device that is open exclusively has to run for what is heard; null for one in shared mode.</summary>
    public int? ExclusiveRate => RateFor(Playing!.Track) is > 0 and var rate ? rate : null;

    /// <summary>The chosen device is there, if any is chosen.</summary>
    public bool IsOnPresentDevice => Chosen is null || IsPluggedIn(Chosen);

    public bool IsPluggedIn(CaptureDevice device) => !_unplugged.Contains(device);

    /// <summary>The chosen device went.</summary>
    public void Unplug(CaptureDevice device)
    {
        _unplugged.Add(device);
        if (device != Chosen || !_hasOutput || !_isOnChosen) return;
        var wasPlaying = State == PlayerState.Playing;
        LoseOutput();
        if (!wasPlaying) return;
        State = PlayerState.Paused;
        (_pausedAtLeast, _toldMissing) = (Position.Low, false);
        _lost = device.Device.Name;
    }

    /// <summary>Whether plugging it in can't be taken for anything else: the chosen device is only used again by a start or when playback resumes from silence.</summary>
    public bool CanPlugIn(CaptureDevice device) =>
        device != Chosen || !_hasOutput || (State == PlayerState.Paused && _fade.High == 0 && _delay.High == 0);

    public void PlugIn(CaptureDevice device) => _unplugged.Remove(device);

    private void LoseOutput()
    {
        _hasOutput = false;
        _fade = _delay = (0, 0);
        Overlap = 0;
    }

    /// <summary>Whether losing the default device can't pause playback, as it does when one was lost 2 s ago and none has played steadily since.</summary>
    public bool CanLoseDefault => _sinceLoss is null or < SteadyAfter;

    /// <summary>Another device takes the place of the default one.</summary>
    /// <param name="isLost">The one before was unplugged. What is paused then goes on once it is to play again.</param>
    public void ChangeDefault(bool isLost)
    {
        if (isLost) _sinceLoss ??= 0;
        if (isLost && State == PlayerState.Paused && _hasOutput && !_isOnChosen)
        {
            LoseOutput();
        }
        else if (State == PlayerState.Paused && _hasOutput && !_isOnChosen)
        {
            FindDevice(); // the output is opened anew, and the chosen one may be there again
            _saysDevice = false; // which is only told once it plays
        }

        if (_delay.High > 0) _delay = (0, _delay.High + Cut);
        if (_hasOutput && !_isOnChosen) _atFullLevel = 0;
    }

    // ------------------------------------------------------------------ comparing

    /// <summary>What Now Playing says that isn't as expected; null when all is.</summary>
    public string? FindDifference(NowPlayingSnapshot now, double tolerance)
    {
        if (now.State != State) return $"the state is {now.State}, not {State}";
        if (!now.Entries.Select(NameOf).SequenceEqual(Entries.Select(entry => entry.ToString()))) return $"the list is {Names(now.Entries)}, not {string.Concat(Entries)}";
        for (var i = 0; i < Entries.Count; i++)
        {
            if ((Entries[i].Id ??= now.Entries[i].Id) != now.Entries[i].Id) return $"place {i + 1} of the list holds another Entry of the same Track";
        }

        if (now.Playing?.Entry.Id != Playing?.Id) return $"the playing Entry is {(now.Playing is { } playing ? NameOf(playing.Entry) + " " + playing.Entry.Id : "none")}, not {Playing} {Playing?.Id}";
        if (!now.Queued.Select(entry => (EntryId?)entry.Id).SequenceEqual(Queued.Select(entry => entry.Id))) return $"queued are {Names(now.Queued)}, not {string.Concat(Queued)}";
        if (now.Repeat != Repeat) return $"repeat is {now.Repeat}, not {Repeat}";
        if (now.StopAfter != StopAfter?.Id) return $"it stops after {now.StopAfter}, not {StopAfter?.Id}";
        if (now.IsPlayingOrPaused && now.Next?.Id != AfterEnd.FirstOrDefault()?.Id) return $"the next Entry is {(now.Next is { } next ? NameOf(next) : "none")}, not {AfterEnd.FirstOrDefault()}";
        var at = now.Position.TotalSeconds;
        if (at < Position.Low - tolerance || at > Position.High + tolerance) return $"the position is {at:0.000}, not {Position.Low:0.000} to {Position.High:0.000}";
        if (Waits) return null; // the output is opened with the file, and nothing is known of it before
        if (now.OutputLoss?.Device != _lost) return $"the lost device is {now.OutputLoss?.Device ?? "none"}, not {_lost ?? "any"}";
        var missing = (State == PlayerState.Playing ? IsMissing : _toldMissing) ? Chosen!.Device.Name : null;
        if (now.IsPlayingOrPaused && now.MissingDevice != missing) return $"the missing device is {now.MissingDevice ?? "none"}, not {missing ?? "any"}";
        var fallsBack = _hasOutput && _saysDevice && _isOnChosen && IsExclusive && (Chosen!.IsInUse || Chosen.RefusesExclusive);
        if (now.IsPlayingOrPaused && now.SharedFallback is not null != fallsBack && !(_mayBeClosed && now.SharedFallback is null)) return $"it {(fallsBack ? "doesn't say" : "says")} that it plays in shared mode instead";
        return null;
    }

    /// <summary>What is sure to be heard alone, and has been for some time; null when that can't be said.</summary>
    public (TestTrack Track, double Low, double High)? Heard(double least) =>
        State == PlayerState.Playing && Overlap == 0 && _delay.High == 0 && _atFullLevel > least + LevelIsFullAfter && Position.Low > least + 0.1 ? (Playing!.Track, Position.Low, Position.High) : null;

    /// <summary>Playback is in a range that includes the reported position: as sharp as that is known from here on.</summary>
    public void Sharpen(double seconds, double tolerance)
    {
        var isStill = State == PlayerState.Paused && _fade.High == 0; // what the fade left open would else stay so for a short Track that starts over and over
        if (State == PlayerState.Playing || isStill) Position = (Math.Max(Position.Low, seconds - tolerance), Math.Min(Position.High, seconds + tolerance));
    }

    /// <summary>The output took no sound for so long while it plays: maybe it started later, or was opened anew.</summary>
    public void FallBehind(double seconds)
    {
        Position = (Math.Max(0, Position.Low - seconds), Position.High);
        _atFullLevel = Math.Max(0, _atFullLevel - seconds);
    }

    private static string NameOf(Entry entry) => Path.GetFileNameWithoutExtension(entry.Path);

    private static string Names(IEnumerable<Entry> entries) => string.Concat(entries.Select(NameOf));

    public override string ToString() =>
        $"[{State} {Playing} at {Position.Low:0.000} to {Position.High:0.000} of {string.Concat(Entries)}, queued {string.Concat(Queued)}, repeat {Repeat}, next {Next}"
        + $"{(StopAfter is null ? "" : $", stops after {StopAfter}")}{(Crossfade is null ? "" : $", crossfade {Crossfade.Period.TotalSeconds} s{(Crossfade.WhenSkipping ? " also when skipping" : "")}")}"
        + $", {(HasSmoothFades ? "smooth" : "short")} fades, on {(_hasOutput ? _isOnChosen ? Chosen!.Device.Name : "the default device" : "no device")}{(IsExclusive ? " exclusively" : "")}{(FixedRate is { } rate ? $" at {rate.SampleRate}" : "")}]";
}
