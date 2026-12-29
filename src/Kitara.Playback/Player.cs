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

    /// <summary>
    /// The longest that a fade out may take to be heard to its end. An output that takes no frames any
    /// more, without saying so, would otherwise hold up everything that follows the fade.
    /// </summary>
    private static readonly TimeSpan FadeLimit = TimeSpan.FromSeconds(3);

    /// <summary>The longest that closing waits for its cut: a few periods of a device.</summary>
    private static readonly TimeSpan ClosingLimit = TimeSpan.FromMilliseconds(50);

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

        /// <summary>It makes way for another file, but the one asked for could not open.</summary>
        public bool WaitsForAnother { get; init; }
    }

    /// <summary>The file that is to start by itself when the open one ends.</summary>
    private sealed class NextFile(string path, Crossfade? crossfade)
    {
        public string Path { get; } = path;

        public Crossfade? Crossfade { get; set; } = crossfade;

        /// <summary>Whether the engine can start it.</summary>
        public bool IsReady { get; set; }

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
    private readonly ITimer _fadeTimer; // runs out when a fade takes too long
    private Fade? _fade;
    private NextFile? _next;
    private int _joinCount;
    private PlayerError? _brokenOnPause; // the file broke while paused: Play fails with it

    public Player(IAudioEngine engine, ILogger<Player> logger, TimeProvider? time = null)
    {
        _fadeTimer = (time ?? TimeProvider.System).CreateTimer(_ => TryPost(GiveUpFade), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _engine = engine;
        _logger = logger;
        _engine.Ended += OnEnded;
        _engine.Joined += OnJoined;
        _engine.FadedOut += OnFadedOut;
        _engine.Failed += OnFailed;
        _engine.DurationChanged += OnDurationChanged;
        _thread = new Thread(Run) { IsBackground = true, Name = ThreadName };
        _thread.Start();
    }

    public PlayerSnapshot Current => Volatile.Read(ref _current);

    public event EventHandler<PlayerSnapshot>? Changed;

    public Task<PlayerSnapshot> OpenAsync(string path) => OpenAsync(() => OpenAndPlay(path));

    public Task<PlayerSnapshot> OpenPausedAsync(string path, TimeSpan position) => OpenAsync(() => OpenAndPause(path, position));

    private Task<PlayerSnapshot> OpenAsync(Action open)
    {
        var done = new TaskCompletionSource<PlayerSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!TryPost(() =>
            {
                try { open(); }
                finally { done.SetResult(_current); }
            }))
            done.SetResult(Current);
        return done.Task;
    }

    public void Play() => TryPost(DoPlay);

    public void Pause() => TryPost(DoPause);

    public void TogglePlayPause() => TryPost(() =>
    {
        if (_current.State == PlayerState.Playing) DoPause();
        else DoPlay();
    });

    public void Stop() => TryPost(() => DoStop());

    public void Seek(TimeSpan position) => TryPost(() => DoSeek(position));

    public Task<PlayerError?> PrepareNextAsync(string path, Crossfade? crossfade = null)
    {
        var next = new NextFile(path, crossfade);
        if (!TryPost(() => PrepareNext(next))) next.Done.TrySetResult(null);
        return next.Done.Task;
    }

    public Task<PlayerSnapshot> HoldNextAsync()
    {
        var done = new TaskCompletionSource<PlayerSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!TryPost(() =>
            {
                // Now Playing waits for the answer, so there is one whatever fails.
                try
                {
                    KeepFromJoining();
                    if (_next is { } next) next.IsHeld = true;
                }
                finally
                {
                    done.SetResult(_current);
                }
            }))
            done.SetResult(Current);
        return done.Task;
    }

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

    public void SetSmoothFades(bool on) => _fades = on ? Fades.Smooth : Fades.Short;

    public void Dispose()
    {
        if (_queue.IsAddingCompleted) return;
        _engine.Ended -= OnEnded;
        _engine.Joined -= OnJoined;
        _engine.FadedOut -= OnFadedOut;
        _engine.Failed -= OnFailed;
        _engine.DurationChanged -= OnDurationChanged;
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
            var wait = _current.State == PlayerState.Playing ? PositionInterval : Timeout.InfiniteTimeSpan;
            try
            {
                if (_queue.TryTake(out var action, wait))
                {
                    FollowJoin(); // a command is about the file that is heard
                    action();
                }

                if (_current.State == PlayerState.Playing && Stopwatch.GetElapsedTime(_lastPositionUpdate) >= PositionInterval)
                    UpdatePosition();
            }
            catch (InvalidOperationException) when (_queue.IsCompleted)
            {
                break;
            }
            catch (Exception ex)
            {
                LogCommandFailed(_logger, ex);
            }
        }
    }

    /// <summary>The open file is heard: it plays, or still fades out.</summary>
    private bool IsSounding => _fade is not null || _current.State == PlayerState.Playing;

    private void CloseWithoutClick()
    {
        if (IsSounding)
        {
            _engine.FadeOut(TimeSpan.Zero);
            SpinWait.SpinUntil(() => _engine.IsFadedOut, ClosingLimit);
        }

        _engine.Close();
    }

    /// <summary>Fades out over <paramref name="length"/>, or sooner when a fade under way ends sooner, and does what <paramref name="fade"/> says then.</summary>
    private void FadeOut(TimeSpan length, Fade fade)
    {
        _engine.FadeOut(length);
        if (_fade is null) _fadeTimer.Change(FadeLimit, Timeout.InfiniteTimeSpan);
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

    /// <summary>Has the engine open the next file, unless a file that is still to take over needs the room.</summary>
    private void OpenNext()
    {
        if (_next is not { } next || _fade is { Then: AfterFade.Switch }) return;
        next.IsReady = false;
        var opening = next.Opening = _engine.PrepareNextAsync(next.Path);
        opening.ContinueWith(opened => TryPost(() => TakeOpenedNext(next, opened)), TaskScheduler.Default);
    }

    private void TakeOpenedNext(NextFile next, Task<AudioOpenResult> opened)
    {
        if (next != _next || next.Opening != opened) return; // discarded, or opened again since
        if (opened.Result is { Succeeded: false } failed)
        {
            _next = null;
            next.Done.TrySetResult(new PlayerError(failed.Error, next.Path, failed.Message ?? failed.Error.ToString()));
            StopIfEnded();
            return;
        }

        next.IsReady = true;
        JoinWhenReady();
        next.Done.TrySetResult(null);
    }

    /// <summary>Lets the next file start where the open one ends or their crossfade begins, or at once if it waited for this. Not while a fade leads somewhere else first.</summary>
    private void JoinWhenReady()
    {
        if (_next is { IsReady: true, IsHeld: false } && _fade is null or { Then: AfterFade.Hold, SeekTo: null }) _engine.JoinPrepared(_next.Crossfade);
    }

    /// <summary>From here on the open file stays the open one, until <see cref="JoinWhenReady"/>.</summary>
    private void KeepFromJoining()
    {
        if (!_engine.HoldJoin()) FollowJoin();
    }

    private void DropNext()
    {
        KeepFromJoining();
        if (_next is not { } next) return;
        _next = null;
        if (next.Opening is not null) _engine.DropPrepared(); // else what is prepared there is to take over from the open one
        next.Done.TrySetResult(null);
    }

    /// <summary>The next file is heard: it is the open one now.</summary>
    private void FollowJoin()
    {
        if (!_engine.HasJoined || _next is not { } next) return;
        // Before the engine reports anything about it.
        Interlocked.Increment(ref _openId);
        Interlocked.Increment(ref _heardFile);
        var file = _engine.FollowJoin()!;
        _next = null;
        _joinCount++;
        _brokenOnPause = null;
        LogPlaying(_logger, next.Path);
        Publish(new PlayerSnapshot(_current.State, next.Path, file.Duration, _engine.Position, null));
    }

    /// <summary>Stops when the open file has ended and there is nothing left to wait for.</summary>
    private void StopIfEnded()
    {
        if (_next is null && _fade is null && _current.State == PlayerState.Playing && _engine.HasEnded) DoStop(hasEnded: true);
    }

    // ------------------------------------------------------------------ opening and transport

    private void OpenAndPlay(string path)
    {
        DropNext();
        if (IsSounding)
        {
            ReplaceAndPlay(path);
            return;
        }

        if (OpenFile(path) is not { } file || !StartOutput(path)) return;
        LogPlaying(_logger, path);
        Publish(new PlayerSnapshot(PlayerState.Playing, path, file.Duration, TimeSpan.Zero, null));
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
        var opened = _engine.Prepare(path);
        if (opened.File is not { } file)
        {
            _fade = new Fade(AfterFade.Close) { WaitsForAnother = true };
            FailToOpen(path, opened);
            return;
        }

        LogPlaying(_logger, path);
        Publish(new PlayerSnapshot(PlayerState.Playing, path, file.Duration, TimeSpan.Zero, null));
    }

    private void OpenAndPause(string path, TimeSpan position)
    {
        DropNext();
        EndFade(); // what is heard ends here
        if (OpenFile(path) is not { } file) return;
        // A seek to the end would end the file.
        if (file.Duration == TimeSpan.Zero || position < file.Duration) _engine.Seek(position);
        var reached = _engine.Position;
        if (reached == TimeSpan.Zero) _engine.Close();
        Publish(new PlayerSnapshot(reached == TimeSpan.Zero ? PlayerState.Stopped : PlayerState.Paused, path, file.Duration, reached, null));
    }

    /// <summary>Opens the file in the engine; null when that failed, which is then published.</summary>
    private AudioFileInfo? OpenFile(string path)
    {
        // From here on, what the Audio threads report (a failure, a length) belongs to this file;
        // a report read before (the previous file's, queued behind this open) is stale.
        Interlocked.Increment(ref _openId);
        _firstOnOutput = Interlocked.Increment(ref _heardFile);
        _brokenOnPause = null;
        var opened = _engine.Open(path);
        if (opened.Succeeded) return opened.File;
        FailToOpen(path, opened);
        return null;
    }

    private void FailToOpen(string path, AudioOpenResult opened) =>
        Fail(new PlayerError(opened.Error, path, opened.Message ?? opened.Error.ToString()));

    private void DoPlay()
    {
        switch (_current.State)
        {
            case PlayerState.Paused when _brokenOnPause is { } error:
                EndFade();
                _engine.Close();
                Fail(error);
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
                break;
            case PlayerState.Paused:
                ResumeFromSilence(_fades.Resume);
                break;
            case PlayerState.Stopped when _current.HasPlayableFile:
                OpenAndPlay(_current.Path); // from the start
                break;
        }
    }

    private void Resume(TimeSpan fadeIn)
    {
        if (StartOutput(_current.Path!, fadeIn)) Publish(_current with { State = PlayerState.Playing, Position = _engine.Position });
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
        if (_current.State != PlayerState.Playing) return;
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
        Publish(_current with { State = PlayerState.Stopped, Position = TimeSpan.Zero, HasEnded = hasEnded });
    }

    private void DoSeek(TimeSpan position)
    {
        if (!_current.IsPlayingOrPaused) return;
        KeepFromJoining();
        if (position < TimeSpan.Zero) position = TimeSpan.Zero;
        // A zero duration means unknown: the engine then stops at the real end (a seek past it ends the track).
        if (_current.Duration > TimeSpan.Zero && position > _current.Duration) position = _current.Duration;
        _brokenOnPause = null; // it may be whole there
        if (_fade is { Then: AfterFade.Switch })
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

    /// <summary>What faded out is silent: goes on to the state asked for last.</summary>
    private void FinishFade(Fade fade)
    {
        EndFade();
        switch (fade.Then)
        {
            case AfterFade.Close:
                _engine.Close();
                return;
            case AfterFade.Switch:
                Interlocked.Increment(ref _heardFile); // before it can fail
                _engine.SwitchToPrepared();
                if (fade.SeekTo is { } position) _engine.Seek(position);
                OpenNext();
                break;
            case AfterFade.Hold when fade.SeekTo is not null:
                _engine.SwitchToPrepared();
                break;
        }

        JoinWhenReady();
        GoOnFromSilence(fade);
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
            FinishOnNewOutput(fade);
        }
    }

    /// <summary>The output is lost, so the fade is over: goes on to the state asked for last on one opened again.</summary>
    private void FinishOnNewOutput(Fade fade)
    {
        EndFade();
        var position = fade.SeekTo ?? (fade.Then == AfterFade.Hold ? _engine.Position : TimeSpan.Zero);
        if (OpenFile(_current.Path!) is null) return;
        if (position > TimeSpan.Zero) _engine.Seek(position);
        OpenNext();
        GoOnFromSilence(fade);
    }

    private void UpdatePosition()
    {
        // The engine's is the old file's, or from before a seek, while that fades out.
        var position = _fade is null ? _engine.Position : _current.Position;
        if (position == _current.Position) _lastPositionUpdate = Stopwatch.GetTimestamp();
        else Publish(_current with { Position = position });
    }

    private void Fail(PlayerError error)
    {
        DropNext();
        LogFailed(_logger, error.Path, error.Error, error.Message);
        Publish(new PlayerSnapshot(PlayerState.Stopped, error.Path, TimeSpan.Zero, TimeSpan.Zero, error));
    }

    private void Publish(PlayerSnapshot snapshot)
    {
        snapshot = snapshot with { OpenId = _openId, JoinCount = _joinCount };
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
            return;
        }

        // While it fades out nothing follows by itself: a pause then stays one, at the end of the file.
        // The fade has nothing left to be heard on.
        if (_engine.IsFadedOut) FinishFade(fade);
        else _engine.FadeOut(TimeSpan.Zero);
    });

    private void OnJoined(object? sender, EventArgs e) => TryPost(FollowJoin);

    // A command queued before this runs may have turned the fade around: IsFadedOut then says false.
    private void OnFadedOut(object? sender, EventArgs e) => TryPost(() =>
    {
        if (_fade is { } fade && _engine.IsFadedOut) FinishFade(fade);
    });

    private void OnFailed(object? sender, AudioFailedEventArgs e)
    {
        var file = Volatile.Read(ref _heardFile);
        TryPost(() => DoFail(file, e));
    }

    private void DoFail(int file, AudioFailedEventArgs e)
    {
        var error = new PlayerError(e.Error, _current.Path ?? "", e.Message);
        // The output goes on from one file to the next, so when it fails the one that is heard by now does.
        if (error.IsOfOutput ? file < _firstOnOutput : file != _heardFile) return;
        if (_fade is { Then: not AfterFade.Hold } ending)
        {
            // That file was over: how it fails is of no interest, and what is buffered lasts for its fade.
            if (!error.IsOfOutput) return;
            if (ending.Then == AfterFade.Switch)
            {
                FinishOnNewOutput(ending);
                return;
            }

            EndFade();
            _engine.Close();
            return;
        }

        if (!_current.IsPlayingOrPaused) return;
        if (_current.State == PlayerState.Paused && !error.IsOfOutput)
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
