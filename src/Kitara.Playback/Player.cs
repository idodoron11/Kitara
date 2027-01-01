using System.Collections.Concurrent;
using System.Diagnostics;
using Kitara.Audio;
using Microsoft.Extensions.Logging;

namespace Kitara.Playback;

/// <summary>The product <see cref="IPlayer"/>, over an <see cref="IAudioEngine"/>.</summary>
public sealed partial class Player : IPlayer
{
    /// <summary>The name of Playback's own thread, where commands run and events are raised.</summary>
    public const string ThreadName = "kitara-playback";

    private static readonly TimeSpan PositionInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>How often it asks whether what fades out is silent. The engine says so itself, and sooner, but not while a disk holds up the producer of that file.</summary>
    private static readonly TimeSpan FadeInterval = TimeSpan.FromMilliseconds(20);

    /// <summary>
    /// The longest that a fade out may take to be heard to its end. An output that takes no frames any
    /// more, without saying so, would otherwise hold up everything that follows the fade.
    /// </summary>
    private static readonly TimeSpan FadeLimit = TimeSpan.FromSeconds(3);

    /// <summary>The longest that a file waits for more of the one it overlaps. A disk that is only slow for a moment catches up sooner.</summary>
    private static readonly TimeSpan HeldUpLimit = TimeSpan.FromMilliseconds(200);

    /// <summary>The longest that closing waits for its cut: a few periods of a device.</summary>
    internal static readonly TimeSpan ClosingLimit = TimeSpan.FromMilliseconds(50);

    /// <summary>What becomes of the engine's file once it has faded out.</summary>
    private enum AfterFade
    {
        /// <summary>It stays open: paused, or playing again from another position.</summary>
        Hold,

        /// <summary>It closes.</summary>
        Close,

        /// <summary>It makes way for the prepared file, which is the snapshot's.</summary>
        Switch,
    }

    /// <summary>
    /// A fade out under way. The snapshot is at the state asked for from the start, and later commands
    /// change this, so where a fade leads is always what was asked for last.
    /// </summary>
    private sealed record Fade(AfterFade Then)
    {
        /// <summary>Where playback goes first: in the prepared file for a <see cref="AfterFade.Switch"/>, else prepared in the engine.</summary>
        public TimeSpan? SeekTo { get; init; }

        /// <summary>It only bridges a seek while playing, so it comes back as fast as it went.</summary>
        public bool IsCut { get; init; }

        /// <summary>
        /// For a <see cref="AfterFade.Switch"/>: nothing falls silent, but the prepared file starts beside the one that is heard, as soon as
        /// what is left of an earlier one has gone. That takes a moment. What else is asked meanwhile makes it an ordinary switch.
        /// </summary>
        public Crossfade? Crossfade { get; init; }

        /// <summary>For that: what is left of an earlier one has gone.</summary>
        public Task HasRoom { get; init; } = Task.CompletedTask;

        /// <summary>For a <see cref="AfterFade.Switch"/>: the disk held the file up when it was asked for, so it is not known to be there.</summary>
        public bool IsFileLate { get; init; }

        /// <summary>It makes way for another file, but the one asked for could not open.</summary>
        public bool WaitsForAnother { get; init; }
    }

    /// <summary>The file that is to start by itself when the open one ends.</summary>
    private sealed class NextFile(string path, Crossfade? crossfade, IFileEqualiser? equaliser)
    {
        public string Path { get; } = path;

        public Crossfade? Crossfade { get; set; } = crossfade;

        public IFileEqualiser? Equaliser { get; } = equaliser;

        /// <summary>Whether the engine can start it.</summary>
        public bool IsReady { get; set; }

        /// <summary>What the engine found when it opened it.</summary>
        public AudioFileInfo? File { get; set; }

        /// <summary>Whether it is still to be found out if it is the one to follow.</summary>
        public bool IsHeld { get; set; }

        /// <summary>What the engine is doing to open it; null while that has to wait.</summary>
        public Task<AudioOpenResult>? Opening { get; set; }

        public TaskCompletionSource<PlayerError?> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly IAudioEngine _engine;
    private readonly ILogger<Player> _logger;
    private readonly BlockingCollection<Action> _queue = new();
    private readonly Thread _thread;
    private PlayerSnapshot _current = PlayerSnapshot.Empty;
    private long _lastPositionUpdate;
    private int _openId; // counts, on Playback's thread, the files asked for
    private int _heardFile; // counts, on Playback's thread, the files the engine plays: one asked for only becomes that once the one before has faded out or ended
    private int _firstOnOutput; // of those: the first that the output played since it opened
    private volatile Fades _fades = Fades.Smooth;
    private readonly TimeProvider _time, _closingTime;
    private TimeSpan? _heldUpAt; // where a crossfade stands still
    private long _heldUpSince;
    private readonly ITimer _fadeTimer; // runs out when a fade takes too long
    private Fade? _fade;
    private NextFile? _next;
    private bool _joinWaitsForDisk; // that file may start, but first the place asked for in the open one is to be heard
    private IFileEqualiser? _equaliser; // of the snapshot's file
    private int _joinCount;
    private string? _missingDevice; // as in the snapshots
    private SharedFallback? _sharedFallback; // likewise
    private int _outputChoice; // likewise
    private OutputLoss? _loss; // likewise
    private bool _startsAnew = true; // the next start is one from stop: nothing plays that it goes on from
    private PlayerError? _brokenOnPause; // the file broke while paused: Play fails with it

    /// <param name="time">What the player's limits and waits go by, all but one.</param>
    /// <param name="closingTime">What <see cref="ClosingLimit"/> goes by. The player's thread stands still for it, so it is the real time unless told otherwise, even when <paramref name="time"/> isn't.</param>
    public Player(IAudioEngine engine, ILogger<Player> logger, TimeProvider? time = null, TimeProvider? closingTime = null)
    {
        _time = time ?? TimeProvider.System;
        _closingTime = closingTime ?? TimeProvider.System;
        _fadeTimer = _time.CreateTimer(_ => OnFadeTakesTooLong(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _engine = engine;
        _logger = logger;
        _engine.Ended += OnEnded;
        _engine.Joined += OnJoined;
        _engine.FadedOut += OnFadedOut;
        _engine.Failed += OnFailed;
        _engine.DurationChanged += OnDurationChanged;
        _engine.DefaultDeviceChanged += OnDefaultDeviceChanged;
        _thread = new Thread(Run) { IsBackground = true, Name = ThreadName };
        _thread.Start();
    }

    public PlayerSnapshot Current => Volatile.Read(ref _current);

    public event EventHandler<PlayerSnapshot>? Changed;

    public Task<PlayerSnapshot> OpenAsync(string path, Crossfade? crossfade = null, IFileEqualiser? equaliser = null) => RunAsync(() => OpenAndPlay(path, equaliser, crossfade));

    public Task<PlayerSnapshot> OpenPausedAsync(string path, TimeSpan position, IFileEqualiser? equaliser = null) => RunAsync(() => OpenAndPause(path, equaliser, position));

    public void Play() => TryPost(DoPlay);

    public void Pause() => TryPost(DoPause);

    public void TogglePlayPause() => TryPost(() =>
    {
        if (_current.State == PlayerState.Playing) DoPause();
        else DoPlay();
    });

    public void Stop() => TryPost(() =>
    {
        DoStop();
        _startsAnew = true; // also when it had stopped by itself
    });

    public void Seek(TimeSpan position) => TryPost(() => DoSeek(position));

    public Task<PlayerError?> PrepareNextAsync(string path, Crossfade? crossfade = null, IFileEqualiser? equaliser = null)
    {
        var next = new NextFile(path, crossfade, equaliser);
        if (!TryPost(() => PrepareNext(next))) next.Done.TrySetResult(null);
        return next.Done.Task; // once it is no longer _next, or can start: at the latest when the thread ends
    }

    public Task<PlayerSnapshot> HoldNextAsync() => RunAsync(() =>
    {
        Try(KeepFromJoining); // if that fails, where the player is is still the answer
        if (_next is { } next) next.IsHeld = true;
    });

    public void LetNextStart(Crossfade? crossfade = null) => TryPost(() =>
    {
        if (_next is not { } next) return;
        next.Crossfade = crossfade;
        next.IsHeld = false;
        JoinWhenReady();
    });

    public void DiscardNext() => TryPost(() =>
    {
        DropNext();
        StopIfEnded();
    });

    public void SetVolume(double gain) => _engine.SetVolume(gain);

    public void UpdateEqualiser() => _engine.UpdateEqualiser();

    public void SetBufferLength(TimeSpan length)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(length, BufferLengths.Normal);
        TryPost(() => _engine.BufferLength = length);
    }

    public void SetSmoothFades(bool on) => _fades = on ? Fades.Smooth : Fades.Short;

    public void BeginToClose() => _engine.BeginToClose();

    public void Dispose()
    {
        if (_queue.IsAddingCompleted) return;
        _engine.Ended -= OnEnded;
        _engine.Joined -= OnJoined;
        _engine.FadedOut -= OnFadedOut;
        _engine.Failed -= OnFailed;
        _engine.DurationChanged -= OnDurationChanged;
        _engine.DefaultDeviceChanged -= OnDefaultDeviceChanged;
        _engine.BeginToClose();
        _engine.StopWaiting();
        TryPost(CloseWithoutClick);
        _queue.CompleteAdding();
        if (Thread.CurrentThread != _thread) _thread.Join();
        _fadeTimer.Dispose();
    }

    // ------------------------------------------------------------------ Playback's thread

    private void Run()
    {
        while (!_queue.IsCompleted)
        {
            var wait = _fade is not null || IsOpening || _joinWaitsForDisk ? FadeInterval : _current.State == PlayerState.Playing ? PositionInterval : Timeout.InfiniteTimeSpan;
            if (_queue.TryTake(out var action, wait))
            {
                Try(FollowJoin); // a command is about the file that is heard
                Try(action);
            }
            else
            {
                // The engine raises both, but not while a disk holds up the producer that would.
                Try(FollowJoin);
                Try(FinishSilentFade);
            }

            if (_current.State == PlayerState.Playing && Stopwatch.GetElapsedTime(_lastPositionUpdate) >= PositionInterval) Try(UpdatePosition);
            Try(EndHeldUpCrossfade);
            Try(FollowOpening);
            if (_joinWaitsForDisk) Try(JoinWhenReady);
            Try(WatchOutput);
        }

        _next?.Done.TrySetResult(null); // all else that was asked has run
    }

    /// <summary>Runs one step. What it throws is logged and holds up nothing that comes after it.</summary>
    private void Try(Action step)
    {
        try
        {
            step();
        }
        catch (Exception ex)
        {
            LogCommandFailed(_logger, ex);
        }
    }

    /// <summary>The open file is heard: it plays, or still fades out.</summary>
    private bool IsSounding => _fade is not null || (_current.State == PlayerState.Playing && !IsWithoutOutput);

    private void CloseWithoutClick()
    {
        if (IsSounding)
        {
            var since = _closingTime.GetTimestamp();
            _engine.FadeOut(TimeSpan.Zero);
            SpinWait.SpinUntil(() => _engine.IsFadedOut || _closingTime.GetElapsedTime(since) >= ClosingLimit);
        }

        _engine.Close();
    }

    /// <summary>Fades out over <paramref name="length"/>, or sooner when a fade under way ends sooner, and does what <paramref name="fade"/> says then.</summary>
    private void FadeOut(TimeSpan length, Fade fade)
    {
        _engine.FadeOut(length);
        BeginFade(fade);
    }

    private void BeginFade(Fade fade)
    {
        if (_fade is null || fade.Crossfade is not null) _fadeTimer.Change(FadeLimit, Timeout.InfiniteTimeSpan);
        _fade = fade;
    }

    private void EndFade()
    {
        _fade = null;
        _fadeTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    // ------------------------------------------------------------------ the next file

    private void PrepareNext(NextFile next)
    {
        DropNext();
        if (!_current.IsPlayingOrPaused)
        {
            next.Done.TrySetResult(null);
            return;
        }

        _next = next;
        OpenNext();
    }

    /// <summary>Has the engine open the next file, unless a file that is still to take over needs the room, or there is no output: then later.</summary>
    private void OpenNext()
    {
        if (_next is not { } next || _fade is { Then: AfterFade.Switch } || IsWithoutOutput) return;
        next.IsReady = false;
        Task<AudioOpenResult> opening;
        try
        {
            opening = _engine.PrepareNextAsync(next.Path, next.Equaliser);
        }
        catch (Exception ex)
        {
            opening = Task.FromException<AudioOpenResult>(ex);
        }

        next.Opening = opening;
        opening.ContinueWith(opened => TryPost(() => TakeOpenedNext(next, opened)), TaskScheduler.Default);
    }

    private void TakeOpenedNext(NextFile next, Task<AudioOpenResult> opened)
    {
        if (next != _next || next.Opening != opened) return; // discarded, or opened again since
        if (!opened.IsCompletedSuccessfully)
        {
            GiveUpNext(next, opened.Exception?.GetBaseException() ?? new TaskCanceledException(opened));
            return;
        }

        if (opened.Result is { Succeeded: false } failed)
        {
            _next = null;
            next.Done.TrySetResult(new PlayerError(failed.Error, next.Path, failed.Message ?? failed.Error.ToString()));
            StopIfEnded();
            return;
        }

        next.IsReady = true;
        next.File = opened.Result.File;
        JoinWhenReady();
        next.Done.TrySetResult(null); // unless it could not
    }

    /// <summary>The engine threw over the next file: the open one ends as without it.</summary>
    private void GiveUpNext(NextFile next, Exception why)
    {
        LogCommandFailed(_logger, why);
        _next = null;
        next.Done.TrySetResult(new PlayerError(AudioError.UnreadableFile, next.Path, why.Message));
        Try(_engine.DropPrepared);
        TryPost(StopIfEnded); // it may have ended, and what runs now may still count on it
    }

    /// <summary>
    /// Lets the next file start where the open one ends or their crossfade begins, or at once if it waited for this. Not while a fade leads somewhere else first, nor
    /// before the disk has given the place where the open one is to be heard, which may be in the crossfade already.
    /// </summary>
    private void JoinWhenReady()
    {
        _joinWaitsForDisk = false;
        if (_next is not { IsReady: true, IsHeld: false } next || _fade is not (null or { Then: AfterFade.Hold, SeekTo: null })) return;
        if (!_engine.CanJoinPrepared)
        {
            StartNextAfterEnd();
            return;
        }

        if (_engine.IsHeldUp)
        {
            _joinWaitsForDisk = true;
            return;
        }

        try
        {
            _engine.JoinPrepared(next.Crossfade);
        }
        catch (Exception ex)
        {
            GiveUpNext(next, ex);
        }
    }

    /// <summary>
    /// Goes on with a next file that can't start by itself, as the output has to change its rate for it, once the open one has
    /// ended. For all the rest it is as if it had joined.
    /// </summary>
    private void StartNextAfterEnd()
    {
        if (_next is not { IsReady: true, IsHeld: false } next || _fade is not null || _current.State != PlayerState.Playing || IsWithoutOutput) return;
        if (!_engine.HasEnded || _engine.CanJoinPrepared) return;
        // Before the engine reports anything about it.
        Interlocked.Increment(ref _openId);
        _firstOnOutput = Interlocked.Increment(ref _heardFile);
        AudioError error;
        try
        {
            error = _engine.SwitchToPrepared();
        }
        catch (Exception ex)
        {
            GiveUpNext(next, ex);
            return;
        }

        _next = null;
        _equaliser = next.Equaliser;
        next.Done.TrySetResult(null);
        _joinCount++;
        _brokenOnPause = null;
        if (error == AudioError.None) error = _engine.Play();
        LogPlaying(_logger, next.Path);
        Publish(new PlayerSnapshot(PlayerState.Playing, next.Path, next.File?.Duration ?? TimeSpan.Zero, TimeSpan.Zero, null));
        if (error != AudioError.None) LoseOutputOfSwitch(TimeSpan.Zero, error);
        else WatchOutputAnew(_time.GetTimestamp());
    }

    /// <summary>The output that was opened again at another rate for a file is not there.</summary>
    private void LoseOutputOfSwitch(TimeSpan position, AudioError why)
    {
        LetGoOfOutput(position);
        DoWithoutOutput(why);
    }

    /// <summary>From here on the open file stays the open one, until <see cref="JoinWhenReady"/>.</summary>
    private void KeepFromJoining()
    {
        if (IsCrossfadePending) return; // it is the file asked for that is to start; nothing follows that yet
        if (!_engine.HoldJoin()) FollowJoin();
    }

    private void DropNext()
    {
        Try(KeepFromJoining); // a stop or another file does not depend on it
        if (_next is not { } next) return;
        _next = null;
        if (next.Opening is not null) Try(_engine.DropPrepared); // else what is prepared there is to take over from the open one
        next.Done.TrySetResult(null);
    }

    /// <summary>The next file is heard: it is the open one now.</summary>
    private void FollowJoin()
    {
        if (!_engine.HasJoined) return;
        if (IsCrossfadePending)
        {
            FollowCrossfade();
            return;
        }

        if (_next is not { } next) return;
        // Before the engine reports anything about it.
        Interlocked.Increment(ref _openId);
        Interlocked.Increment(ref _heardFile);
        var failure = TakeOver(out var file);
        _next = null;
        _equaliser = next.Equaliser;
        next.Done.TrySetResult(null);
        _joinCount++;
        _brokenOnPause = null;
        LogPlaying(_logger, next.Path);
        Publish(new PlayerSnapshot(_current.State, next.Path, file?.Duration ?? TimeSpan.Zero, failure is null ? _engine.Position : TimeSpan.Zero, null));
        FailAfterTakeOver(failure);
    }

    /// <summary>Has the engine make the file that has started the open one. Null, or what it threw.</summary>
    private Exception? TakeOver(out AudioFileInfo? file)
    {
        try
        {
            file = _engine.FollowJoin();
            return null;
        }
        catch (Exception ex)
        {
            LogCommandFailed(_logger, ex);
            file = null;
            return ex;
        }
    }

    /// <summary>After a <paramref name="failure"/> to take it over the file is the one that is heard, but the engine cannot go on with it.</summary>
    private void FailAfterTakeOver(Exception? failure)
    {
        if (failure is not null) DoFail(_heardFile, new AudioFailedEventArgs(AudioError.UnreadableFile, failure.Message));
    }

    /// <summary>Stops when the open file has ended and there is nothing left to wait for.</summary>
    private void StopIfEnded()
    {
        if (_next is null && _fade is null && _current.State == PlayerState.Playing && _engine.HasEnded) DoStop(hasEnded: true);
    }

    // ------------------------------------------------------------------ opening and transport

    private void OpenAndPlay(string path, IFileEqualiser? equaliser, Crossfade? crossfade = null)
    {
        DropNext();
        HoldCrossfade();
        _equaliser = equaliser;
        _isResuming = false;
        if (IsWithoutOutput && !IsOpening && _current.State == PlayerState.Playing)
        {
            WaitToPlay(path);
            return;
        }

        _lost = null;
        var isInOldMode = PrepareNewStart();
        if (crossfade is not null && CanCrossfade && !isInOldMode)
        {
            CrossfadeAndPlay(path, crossfade);
            return;
        }

        if (isInOldMode || (_current.State == PlayerState.Stopped && _engine.HasMissingDeviceReturned))
        {
            // This start is on another device, or in another mode, so nothing waits for what still fades out.
            CloseWithoutClick();
            EndFade();
        }

        if (IsSounding)
        {
            ReplaceAndPlay(path);
            return;
        }

        _resumesAt = null;
        var opened = OpenInEngine(path);
        if (opened.IsOnItsWay) _resumesAt = TimeSpan.Zero;
        else if (!opened.Succeeded) FailToOpen(path, opened);
        if (opened.IsOnItsWay || (opened.Succeeded && StartOutput(path))) PublishStarted(path, opened.File);
    }

    /// <param name="file">Null when its disk holds it up: then its length is known once it opens.</param>
    private void PublishStarted(string path, AudioFileInfo? file)
    {
        LogPlaying(_logger, path);
        Publish(new PlayerSnapshot(PlayerState.Playing, path, file?.Duration ?? TimeSpan.Zero, TimeSpan.Zero, null));
    }

    /// <summary>What was to play waits for an output, so this file waits in its place, for as long as that would have. Its length is known only then.</summary>
    private void WaitToPlay(string path)
    {
        Volatile.Write(ref _current, new PlayerSnapshot(PlayerState.Playing, path, TimeSpan.Zero, TimeSpan.Zero, null) { OpenId = _openId });
        _resumesAt = TimeSpan.Zero;
        GoOnWithOutput(Fades.Cut);
        if (IsWithoutOutput && _current.State == PlayerState.Playing) Publish(_current);
    }

    /// <summary>
    /// Opens the file while the one that is heard fades out, and starts it after that. The player is
    /// at the new file at once: what is asked of it meanwhile is about that one. After a pause or a stop
    /// nobody waits for a fade, so the rest of it is cut short.
    /// </summary>
    private void ReplaceAndPlay(string path)
    {
        var fadesInFull = _current.State == PlayerState.Playing || _fade is { WaitsForAnother: true };
        FadeOut(fadesInFull ? _fades.Replace : TimeSpan.Zero, new Fade(AfterFade.Switch));
        _brokenOnPause = null;
        Interlocked.Increment(ref _openId);
        var opened = _engine.Prepare(path, _equaliser);
        if (opened.IsOnItsWay)
        {
            _fade = new Fade(AfterFade.Switch) { IsFileLate = true };
        }
        else if (!opened.Succeeded)
        {
            _fade = new Fade(AfterFade.Close) { WaitsForAnother = true };
            FailToOpen(path, opened);
            return;
        }

        PublishStarted(path, opened.File);
    }

    /// <summary>What is heard plays at its level, or another file is about to start beside it, or it makes way for one that could not open.</summary>
    private bool CanCrossfade => _fade switch
    {
        null => IsSounding,
        { Crossfade: not null } or { WaitsForAnother: true } => true,
        _ => false,
    };

    /// <summary>
    /// Opens the file while the one that is heard goes on, and starts it beside that one. As in <see cref="ReplaceAndPlay"/>, the player is at the new
    /// file at once.
    /// </summary>
    private void CrossfadeAndPlay(string path, Crossfade crossfade)
    {
        var hasRoom = _engine.EndCrossfadeAsync(); // while the file opens
        Interlocked.Increment(ref _openId);
        var opened = _engine.Prepare(path, _equaliser);
        if (!opened.Succeeded && !opened.IsOnItsWay)
        {
            FadeOut(_fades.Replace, new Fade(AfterFade.Close) { WaitsForAnother = true });
            FailToOpen(path, opened);
            return;
        }

        _brokenOnPause = null;
        if (opened.IsOnItsWay || !_engine.CanJoinPrepared)
        {
            // Nobody knows when the file is there, or the output can't play both at their rates, so this is as without a crossfade.
            FadeOut(_fades.Replace, new Fade(AfterFade.Switch) { IsFileLate = opened.IsOnItsWay });
            PublishStarted(path, opened.File);
            return;
        }

        var isSilent = _fade is { WaitsForAnother: true } && _engine.IsFadedOut; // for one that could not open: there is nothing left to overlap
        if (_fade is { WaitsForAnother: true } && !isSilent)
        {
            EndFade();
            _engine.Play(_fades.Resume); // turns it around
        }

        var fade = new Fade(AfterFade.Switch) { Crossfade = isSilent ? null : crossfade, HasRoom = hasRoom };
        BeginFade(fade);
        PublishStarted(path, opened.File);
        if (!isSilent) StartCrossfadeInTime(fade); // else it starts as after any fade
    }

    private void StartCrossfadeInTime(Fade fade)
    {
        if (fade.HasRoom.IsCompleted) StartCrossfade(fade);
        else fade.HasRoom.ContinueWith(_ => TryPost(() => StartCrossfade(fade)), TaskScheduler.Default);
    }

    /// <summary>The file before the one that is heard has gone, so the prepared one can start.</summary>
    private void StartCrossfade(Fade fade)
    {
        if (!ReferenceEquals(fade, _fade)) return; // something else was asked for meanwhile
        try
        {
            _engine.CrossfadeToPrepared(fade.Crossfade!);
        }
        catch (Exception ex)
        {
            LogCommandFailed(_logger, ex);
            FadeInsteadOfCrossfade(TimeSpan.Zero);
        }
    }

    /// <summary>The file asked for is heard: from here on the engine is at that one, too.</summary>
    private void FollowCrossfade()
    {
        EndFade();
        Interlocked.Increment(ref _heardFile);
        var failure = TakeOver(out _);
        if (failure is null) Publish(_current with { Position = _engine.Position });
        FailAfterTakeOver(failure);
        OpenNext();
    }

    /// <summary>The file asked for is about to start beside the one that is heard.</summary>
    private bool IsCrossfadePending => _fade is { Crossfade: not null };

    /// <summary>From here on no crossfade that was asked for begins by itself: either it has begun, or the file is still only prepared.</summary>
    private void HoldCrossfade()
    {
        if (IsCrossfadePending && !_engine.HoldJoin()) FollowJoin();
    }

    /// <summary>Something is asked of a file that is about to start beside another: it starts once that has faded out instead, as asked. Does nothing once it has started.</summary>
    private void FadeInsteadOfCrossfade(TimeSpan length)
    {
        HoldCrossfade();
        if (_fade is { Crossfade: not null } fade) FadeOut(length, fade with { Crossfade = null });
    }

    private void OpenAndPause(string path, IFileEqualiser? equaliser, TimeSpan position)
    {
        DropNext();
        EndFade(); // what is heard ends here
        _equaliser = equaliser;
        _engine.TryExclusiveAgain();
        _startsAnew = true; // when it plays
        _resumesAt = null;
        var opened = OpenInEngine(path);
        if (opened.IsOnItsWay)
        {
            WaitPausedAt(position, path);
            return;
        }

        if (opened is { Error: AudioError.NoOutputDevice or AudioError.OutputFailed, File: { } known } && position > TimeSpan.Zero && (known.Duration == TimeSpan.Zero || position < known.Duration))
        {
            // The file is fine: it waits there for an output, as after a lost one.
            _resumesAt = position;
            Volatile.Write(ref _current, new PlayerSnapshot(PlayerState.Paused, path, known.Duration, position, null) { OpenId = _openId });
            SayWhyNothingPlays();
            return;
        }

        if (!opened.Succeeded)
        {
            FailToOpen(path, opened);
            return;
        }

        var file = opened.File!;
        // A seek to the end would end the file.
        if (file.Duration == TimeSpan.Zero || position < file.Duration) _engine.Seek(position);
        var reached = _engine.Position;
        if (reached == TimeSpan.Zero) _engine.Close();
        Publish(new PlayerSnapshot(reached == TimeSpan.Zero ? PlayerState.Stopped : PlayerState.Paused, path, file.Duration, reached, null));
    }

    /// <summary>The disk holds up a file that is not to play now: it is closed, and Play opens it again.</summary>
    private void WaitPausedAt(TimeSpan position, string path)
    {
        _engine.DropPrepared();
        _isLate = false;
        _resumesAt = position > TimeSpan.Zero ? position : null;
        Publish(new PlayerSnapshot(position > TimeSpan.Zero ? PlayerState.Paused : PlayerState.Stopped, path, TimeSpan.Zero, position, null));
    }

    /// <summary>Opens the file in the engine, with the equaliser of the one asked for last. When its disk holds it up, the caller says where it goes on (<see cref="IsOpening"/>).</summary>
    private AudioOpenResult OpenInEngine(string path)
    {
        // From here on, what the Audio threads report (a failure, a length) belongs to this file;
        // a report read before (the previous file's, queued behind this open) is stale.
        Interlocked.Increment(ref _openId);
        _firstOnOutput = Interlocked.Increment(ref _heardFile);
        _brokenOnPause = null;
        var opened = _engine.Open(path, _equaliser);
        _isLate = opened.IsOnItsWay;
        return opened;
    }

    private void FailToOpen(string path, AudioOpenResult opened) =>
        Fail(new PlayerError(opened.Error, path, opened.Message ?? opened.Error.ToString()));

    private void DoPlay()
    {
        if (_current.State == PlayerState.Paused)
        {
            var isInOldMode = PrepareNewStart();
            if (isInOldMode && !IsWithoutOutput && !MoveOutput())
            {
                SayWhyNothingPlays();
                return;
            }
        }

        _isResuming |= _fade is { Then: AfterFade.Switch } or { SeekTo: not null };
        switch (_current.State)
        {
            case PlayerState.Paused when _brokenOnPause is { } error:
                EndFade();
                _engine.Close();
                Fail(error);
                break;
            case PlayerState.Paused when IsWithoutOutput:
                GoOnWithOutput(_fades.Resume);
                SayWhyNothingPlays();
                break;
            case PlayerState.Paused when _fade is { Then: AfterFade.Switch } or { SeekTo: not null }:
                Publish(_current with { State = PlayerState.Playing }); // it starts after the fade
                break;
            case PlayerState.Paused when _engine.HasEnded && _next is null: // while it faded out
                DoStop(hasEnded: true);
                break;
            case PlayerState.Paused when _fade is not null:
                EndFade();
                Resume(_fades.Resume);
                SayWhyNothingPlays();
                break;
            case PlayerState.Paused:
                if (!_engine.HasMissingDeviceReturned || MoveOutput()) ResumeFromSilence(_fades.Resume);
                SayWhyNothingPlays();
                break;
            case PlayerState.Stopped when _current.HasPlayableFile:
                _startsAnew = true;
                OpenAndPlay(_current.Path, _equaliser); // from the start
                break;
        }
    }

    private void Resume(TimeSpan fadeIn)
    {
        if (_engine.Play(fadeIn) == AudioError.None)
        {
            _isResuming = false;
            Publish(_current with { State = PlayerState.Playing, Position = _engine.Position });
            StartNextAfterEnd(); // when it was paused there
            return;
        }

        // Not every system says that a device has gone while nothing played on it.
        LetGoOfOutput(_engine.Position);
        GoOnWithOutput(fadeIn);
    }

    /// <summary>Starts where the engine is, fading in unless that is the start of the file, which begins as it was made.</summary>
    private void ResumeFromSilence(TimeSpan fadeIn) => Resume(_engine.Position == TimeSpan.Zero ? TimeSpan.Zero : fadeIn);

    /// <summary>Starts the engine's output; if it will not start, closes the engine and fails.</summary>
    private bool StartOutput(string path, TimeSpan fadeIn = default)
    {
        var started = _engine.Play(fadeIn);
        if (started == AudioError.None) return true;
        _engine.Close();
        Fail(new PlayerError(started, path, "The output device could not be started."));
        return false;
    }

    private void DoPause()
    {
        FadeInsteadOfCrossfade(_fades.Pause);
        if (_current.State != PlayerState.Playing) return;
        if (IsWithoutOutput)
        {
            StopOpening();
            Publish(_current with { State = PlayerState.Paused });
            return;
        }

        if (_fade is null && _engine.HasEnded)
        {
            // It waits for the next file, which would else begin in what is left of the fade.
            _engine.Pause();
            Publish(_current with { State = PlayerState.Paused });
        }
        else if (_fade is null)
        {
            FadeOut(_fades.Pause, new Fade(AfterFade.Hold));
            Publish(_current with { State = PlayerState.Paused, Position = _engine.Position });
        }
        else
        {
            Publish(_current with { State = PlayerState.Paused }); // it doesn't start after the fade
        }
    }

    private void DoStop(bool hasEnded = false)
    {
        if (!_current.IsPlayingOrPaused) return;
        DropNext();
        HoldCrossfade();
        if (IsSounding && !hasEnded)
        {
            FadeOut(_fades.Stop, new Fade(AfterFade.Close));
        }
        else
        {
            EndFade();
            _engine.Close();
        }

        _brokenOnPause = null;
        _resumesAt = null;
        Publish(_current with { State = PlayerState.Stopped, Position = TimeSpan.Zero, HasEnded = hasEnded });
    }

    private void DoSeek(TimeSpan position)
    {
        KeepFromJoining();
        FadeInsteadOfCrossfade(TimeSpan.Zero);
        if (!_current.IsPlayingOrPaused) return;
        if (position < TimeSpan.Zero) position = TimeSpan.Zero;
        // A zero duration means unknown: the engine then stops at the real end (a seek past it ends the track).
        if (_current.Duration > TimeSpan.Zero && position > _current.Duration) position = _current.Duration;
        _brokenOnPause = null; // it may be whole there
        if (IsWithoutOutput)
        {
            _resumesAt = position;
        }
        else if (_fade is { Then: AfterFade.Switch })
        {
            _fade = _fade with { SeekTo = position };
        }
        else if (IsSounding)
        {
            // It is found while the old place still plays, whose rest is then cut.
            _engine.PrepareSeek(position);
            FadeOut(TimeSpan.Zero, (_fade ?? new Fade(AfterFade.Hold) { IsCut = true }) with { SeekTo = position });
        }
        else
        {
            _engine.Seek(position);
            JoinWhenReady();
        }

        LogSeek(_logger, position);
        Publish(_current with { Position = position });
    }

    /// <summary>The file that is heard goes on alone when the one before has had nothing more to give for too long, as on a disk that stalls.</summary>
    private void EndHeldUpCrossfade()
    {
        TimeSpan? place = _current.State == PlayerState.Playing && _engine.IsCrossfadeHeldUp ? _engine.Position : null;
        if (place is null || place != _heldUpAt)
        {
            (_heldUpAt, _heldUpSince) = (place, _time.GetTimestamp());
        }
        else if (_time.GetElapsedTime(_heldUpSince) >= HeldUpLimit)
        {
            _heldUpAt = null;
            _ = _engine.EndCrossfadeAsync();
        }
    }

    /// <summary>What faded out is silent: goes on to the state asked for last.</summary>
    private void FinishFade(Fade fade)
    {
        EndFade();
        switch (fade.Then)
        {
            case AfterFade.Close:
                _engine.Close();
                return;
            case AfterFade.Switch when fade.IsFileLate && !HasCome(fade):
                return;
            case AfterFade.Switch:
                Interlocked.Increment(ref _heardFile); // before it can fail
                if (_engine.SwitchToPrepared() is var error and not AudioError.None)
                {
                    LoseOutputOfSwitch(fade.SeekTo ?? TimeSpan.Zero, error);
                    return;
                }

                if (fade.SeekTo is { } position) _engine.Seek(position);
                OpenNext();
                break;
            case AfterFade.Hold when fade.SeekTo is not null:
                _engine.SwitchToPrepared(); // to a place in the open file: only another file can fail
                break;
        }

        JoinWhenReady();
        GoOnFromSilence(fade);
    }

    /// <summary>
    /// Whether the file that its disk held up is there by now. Else the one before is closed all the same, and it starts as if nothing had played before it: when it
    /// comes, or, paused, with Play. One that could not be opened fails again there.
    /// </summary>
    private bool HasCome(Fade fade)
    {
        if (_engine.FinishOpening() is { Succeeded: true, File: { } file })
        {
            Publish(_current with { Duration = file.Duration });
            return true;
        }

        (_resumesAt, _isLate) = (fade.SeekTo ?? TimeSpan.Zero, false);
        if (_current.State == PlayerState.Playing)
        {
            GoOnWithOutput(Fades.Cut);
            return false;
        }

        _engine.Close();
        _sharedFallback = null; // it isn't open any more
        Publish(_current);
        return false;
    }

    /// <summary>Starts where the engine is or waits there, as the snapshot says.</summary>
    private void GoOnFromSilence(Fade fade)
    {
        if (_current.State == PlayerState.Playing)
        {
            ResumeFromSilence(fade.IsCut ? Fades.Cut : _fades.Resume);
            return;
        }

        _engine.Pause();
        Publish(_current with { Position = _engine.Position });
    }

    // On the timer's thread. The player may be busy, as with a file that is slow to open, so by the time it hears of this another fade may be under way.
    private void OnFadeTakesTooLong()
    {
        var late = Volatile.Read(ref _fade);
        TryPost(() =>
        {
            if (ReferenceEquals(late, _fade)) GiveUpFade();
            else if (_fade is not null) _fadeTimer.Change(FadeLimit, Timeout.InfiniteTimeSpan);
        });
    }

    private void GiveUpFade()
    {
        if (_fade is not { } fade) return;
        LogFadeGivenUp(_logger);
        if (fade.Then == AfterFade.Close)
        {
            EndFade();
            _engine.Close();
        }
        else
        {
            LoseOutput(null);
        }
    }

    private void UpdatePosition()
    {
        // The engine's is the old file's, or from before a seek, while that fades out.
        var position = _fade is null && !IsWithoutOutput ? _engine.Position : _current.Position;
        if (position == _current.Position) _lastPositionUpdate = Stopwatch.GetTimestamp();
        else Publish(_current with { Position = position });
    }

    private void Fail(PlayerError error)
    {
        DropNext();
        _resumesAt = null;
        _startsAnew |= error.IsOfOutput; // nothing follows by itself
        LogFailed(_logger, error.Path, error.Error, error.Message);
        Publish(new PlayerSnapshot(PlayerState.Stopped, error.Path, TimeSpan.Zero, TimeSpan.Zero, error));
    }

    private void Publish(PlayerSnapshot snapshot)
    {
        // Known from the moment that something plays there.
        if (snapshot.State != PlayerState.Paused)
        {
            var plays = snapshot.State == PlayerState.Playing;
            _missingDevice = plays ? _engine.MissingDevice?.Name : null;
            _sharedFallback = plays && _engine.ExclusiveDenial is { } denial ? new SharedFallback(_engine.OutputDevice!.Name, denial) : null;
            _loss = null;
        }

        if (snapshot.State != PlayerState.Playing) (_lost, _isResuming) = (null, false);
        snapshot = snapshot with { OpenId = _openId, JoinCount = _joinCount, MissingDevice = _missingDevice, SharedFallback = _sharedFallback, OutputLoss = _loss, OutputChoice = _outputChoice };
        _lastPositionUpdate = Stopwatch.GetTimestamp();
        Volatile.Write(ref _current, snapshot);
        Changed?.Invoke(this, snapshot);
    }

    // ------------------------------------------------------------------ Audio's threads

    // A seek, stop or open queued before this runs makes the Ended stale: HasEnded then says false.
    private void OnEnded(object? sender, EventArgs e) => TryPost(() =>
    {
        if (!_engine.HasEnded) return;
        if (_fade is not { } fade)
        {
            StopIfEnded(); // else the next file starts when it is ready
            StartNextAfterEnd();
            return;
        }

        if (IsCrossfadePending) return; // the file asked for starts by itself, also after the end

        // While it fades out nothing follows by itself: a pause then stays one, at the end of the file.
        // The fade has nothing left to be heard on.
        if (_engine.IsFadedOut) FinishFade(fade);
        else _engine.FadeOut(TimeSpan.Zero);
    });

    private void OnJoined(object? sender, EventArgs e) => TryPost(FollowJoin);

    private void OnFadedOut(object? sender, EventArgs e) => TryPost(FinishSilentFade);

    // A command that ran before this may have turned the fade around: IsFadedOut then says false.
    private void FinishSilentFade()
    {
        if (_fade is { } fade && _engine.IsFadedOut) FinishFade(fade);
    }

    private void OnFailed(object? sender, AudioFailedEventArgs e)
    {
        var file = Volatile.Read(ref _heardFile);
        TryPost(() => DoFail(file, e));
    }

    private void DoFail(int file, AudioFailedEventArgs e)
    {
        var error = new PlayerError(e.Error, _current.Path ?? "", e.Message);
        // The output goes on from one file to the next, so when it fails the one that is heard by now does.
        if (error.IsOfOutput ? IsWithoutOutput || file < _firstOnOutput || !_engine.HasOutputFailed : file != _heardFile || (e.Path is { } failed && failed != _current.Path)) return;
        if (error.IsOfOutput)
        {
            LoseOutput(e);
            return;
        }

        if (_fade is { Then: not AfterFade.Hold }) return; // that file was over: how it fails is of no interest, and what is buffered lasts for its fade
        if (!_current.IsPlayingOrPaused) return;
        if (_current.State == PlayerState.Paused)
        {
            // Nothing else starts by itself while paused.
            LogFailed(_logger, error.Path, error.Error, error.Message);
            _brokenOnPause = error;
            return;
        }

        EndFade();
        _engine.Close();
        Fail(error);
    }

    private void OnDurationChanged(object? sender, AudioFileInfo file)
    {
        var openId = Volatile.Read(ref _openId);
        TryPost(() =>
        {
            if (openId != _openId || file.Path != _current.Path || !_current.HasPlayableFile) return;
            Publish(_current with { Duration = file.Duration });
            JoinWhenReady(); // a crossfade begins at another place now
        });
    }

    /// <summary>
    /// Queues a command that somebody waits for. The task always completes: with where the player is after the command, or
    /// at once after Dispose; or with what the command threw, which is logged too.
    /// </summary>
    private Task<PlayerSnapshot> RunAsync(Action command)
    {
        var done = new TaskCompletionSource<PlayerSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!TryPost(() =>
            {
                try
                {
                    command();
                    done.SetResult(_current);
                }
                catch (Exception ex)
                {
                    done.SetException(ex);
                    throw;
                }
            }))
            done.SetResult(Current);
        return done.Task;
    }

    private bool TryPost(Action action)
    {
        try
        {
            _queue.Add(action);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false; // disposed
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Playing {Path}")]
    private static partial void LogPlaying(ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Seek to {Position}")]
    private static partial void LogSeek(ILogger logger, TimeSpan position);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Playback of {Path} failed: {Error} ({Detail})")]
    private static partial void LogFailed(ILogger logger, string path, AudioError error, string detail);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The output did not go silent in time; it is given up")]
    private static partial void LogFadeGivenUp(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "A playback command failed unexpectedly")]
    private static partial void LogCommandFailed(ILogger logger, Exception exception);
}
