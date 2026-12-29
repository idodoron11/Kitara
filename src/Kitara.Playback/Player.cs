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
    /// What becomes of the engine's file once it has faded out. The snapshot is at the state asked for
    /// from the start, and later commands change this, so where a fade leads is always what was asked for last.
    /// </summary>
    private enum AfterFade
    {
        /// <summary>No fade out.</summary>
        Nothing,

        /// <summary>It stays open: paused, or playing again from <see cref="_seekAfterFade"/>.</summary>
        Hold,

        /// <summary>It closes.</summary>
        Close,

        /// <summary>It makes way for the prepared file, which is the snapshot's.</summary>
        Switch,
    }

    private readonly IAudioEngine _engine;
    private readonly ILogger<Player> _logger;
    private readonly BlockingCollection<Action> _queue = new();
    private readonly Thread _thread;
    private PlayerSnapshot _current = PlayerSnapshot.Empty;
    private long _lastPositionUpdate;
    private int _openId; // counts, on Playback's thread, the files asked for
    private int _heardFile; // counts, on Playback's thread, the files the engine plays: one asked for only becomes that once the one before has faded out
    private volatile Fades _fades = Fades.Smooth;
    private AfterFade _afterFade; // the engine fades out, and this is what follows
    private TimeSpan? _seekAfterFade; // and goes here first

    public Player(IAudioEngine engine, ILogger<Player> logger)
    {
        _engine = engine;
        _logger = logger;
        _engine.Ended += OnEnded;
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

    public void SetVolume(double gain) => _engine.SetVolume(gain);

    public void SetSmoothFades(bool on) => _fades = on ? Fades.Smooth : Fades.Short;

    public void Dispose()
    {
        if (_queue.IsAddingCompleted) return;
        _engine.Ended -= OnEnded;
        _engine.FadedOut -= OnFadedOut;
        _engine.Failed -= OnFailed;
        _engine.DurationChanged -= OnDurationChanged;
        TryPost(_engine.Close);
        _queue.CompleteAdding();
        if (Thread.CurrentThread != _thread) _thread.Join();
    }

    // ------------------------------------------------------------------ Playback's thread

    private void Run()
    {
        while (!_queue.IsCompleted)
        {
            var wait = _current.State == PlayerState.Playing ? PositionInterval : Timeout.InfiniteTimeSpan;
            try
            {
                if (_queue.TryTake(out var action, wait)) action();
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
    private bool IsSounding => _afterFade != AfterFade.Nothing || _current.State == PlayerState.Playing;

    private void OpenAndPlay(string path)
    {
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
        _engine.FadeOut(_current.State == PlayerState.Playing ? _fades.Replace : TimeSpan.Zero);
        _seekAfterFade = null;
        Interlocked.Increment(ref _openId);
        var opened = _engine.Prepare(path);
        _afterFade = opened.Succeeded ? AfterFade.Switch : AfterFade.Close;
        if (opened.File is not { } file)
        {
            FailToOpen(path, opened);
            return;
        }

        LogPlaying(_logger, path);
        Publish(new PlayerSnapshot(PlayerState.Playing, path, file.Duration, TimeSpan.Zero, null));
    }

    private void OpenAndPause(string path, TimeSpan position)
    {
        _afterFade = AfterFade.Nothing; // what is heard ends here
        _seekAfterFade = null;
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
        Interlocked.Increment(ref _heardFile);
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
            case PlayerState.Paused when _afterFade == AfterFade.Switch || _seekAfterFade is not null:
                Publish(_current with { State = PlayerState.Playing }); // it starts after the fade
                break;
            case PlayerState.Paused when _afterFade == AfterFade.Hold:
                _afterFade = AfterFade.Nothing;
                Resume(_fades.Resume);
                break;
            case PlayerState.Paused when _engine.HasEnded: // while it faded out
                DoStop(hasEnded: true);
                break;
            case PlayerState.Paused:
                Resume(FadeInHere);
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

    /// <summary>The fade in for a start from silence where the engine is: none at the start of a file, which begins as it was made.</summary>
    private TimeSpan FadeInHere => _engine.Position == TimeSpan.Zero ? TimeSpan.Zero : _fades.Resume;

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
        if (_afterFade == AfterFade.Nothing)
        {
            _engine.FadeOut(_fades.Pause);
            _afterFade = AfterFade.Hold;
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
        if (IsSounding && !hasEnded)
        {
            _engine.FadeOut(_fades.Stop);
            _afterFade = AfterFade.Close;
            _seekAfterFade = null;
        }
        else
        {
            _engine.Close();
        }

        Publish(_current with { State = PlayerState.Stopped, Position = TimeSpan.Zero, HasEnded = hasEnded });
    }

    private void DoSeek(TimeSpan position)
    {
        if (!_current.IsPlayingOrPaused) return;
        if (position < TimeSpan.Zero) position = TimeSpan.Zero;
        // A zero duration means unknown: the engine then stops at the real end (a seek past it ends the track).
        if (_current.Duration > TimeSpan.Zero && position > _current.Duration) position = _current.Duration;
        if (_afterFade == AfterFade.Nothing)
        {
            _engine.Seek(position);
        }
        else
        {
            // What is heard is on its way out; the rest of it must not come from the new position.
            if (_afterFade == AfterFade.Hold) _engine.FadeOut(TimeSpan.Zero);
            _seekAfterFade = position;
        }

        LogSeek(_logger, position);
        Publish(_current with { Position = position });
    }

    /// <summary>What faded out is silent: goes on to the state asked for last.</summary>
    private void FinishFade()
    {
        var next = _afterFade;
        _afterFade = AfterFade.Nothing;
        if (next == AfterFade.Close)
        {
            _engine.Close();
            return;
        }

        if (next == AfterFade.Switch)
        {
            Interlocked.Increment(ref _heardFile); // before it can fail
            _engine.SwitchToPrepared();
        }

        GoOnFromSilence();
    }

    /// <summary>Goes to the position asked for during the fade, if any, and starts there or waits, as the snapshot says.</summary>
    private void GoOnFromSilence()
    {
        if (_seekAfterFade is { } position) _engine.Seek(position);
        _seekAfterFade = null;
        if (_current.State == PlayerState.Playing)
        {
            Resume(FadeInHere);
            return;
        }

        _engine.Pause();
        Publish(_current with { Position = _engine.Position });
    }

    private void UpdatePosition()
    {
        // The engine's is the old file's, or from before a seek, while that fades out.
        var position = _afterFade == AfterFade.Nothing ? _engine.Position : _current.Position;
        if (position == _current.Position) _lastPositionUpdate = Stopwatch.GetTimestamp();
        else Publish(_current with { Position = position });
    }

    private void Fail(PlayerError error)
    {
        LogFailed(_logger, error.Path, error.Error, error.Message);
        Publish(new PlayerSnapshot(PlayerState.Stopped, error.Path, TimeSpan.Zero, TimeSpan.Zero, error));
    }

    private void Publish(PlayerSnapshot snapshot)
    {
        snapshot = snapshot with { OpenId = _openId };
        _lastPositionUpdate = Stopwatch.GetTimestamp();
        Volatile.Write(ref _current, snapshot);
        Changed?.Invoke(this, snapshot);
    }

    // ------------------------------------------------------------------ Audio's threads

    // A seek, stop or open queued before this runs makes the Ended stale: HasEnded then says false.
    private void OnEnded(object? sender, EventArgs e) => TryPost(() =>
    {
        if (!_engine.HasEnded) return;
        // While it fades out nothing follows by itself: a pause then stays one, at the end of the file.
        if (_afterFade != AfterFade.Nothing) FinishFade();
        else DoStop(hasEnded: true);
    });

    // A command queued before this runs may have turned the fade around: IsFadedOut then says false.
    private void OnFadedOut(object? sender, EventArgs e) => TryPost(() =>
    {
        if (_afterFade != AfterFade.Nothing && _engine.IsFadedOut) FinishFade();
    });

    private void OnFailed(object? sender, AudioFailedEventArgs e)
    {
        var file = Volatile.Read(ref _heardFile);
        TryPost(() => DoFail(file, e));
    }

    private void DoFail(int file, AudioFailedEventArgs e)
    {
        if (file != _heardFile) return;
        if (_afterFade == AfterFade.Switch)
        {
            FailWhileReplaced(e);
            return;
        }

        var isStopped = _afterFade == AfterFade.Close; // the file was over: its failure is of no interest
        if (!isStopped && !_current.IsPlayingOrPaused) return;
        _afterFade = AfterFade.Nothing;
        _seekAfterFade = null;
        _engine.Close();
        if (!isStopped) Fail(new PlayerError(e.Error, _current.Path!, e.Message));
    }

    /// <summary>The file that was fading out is gone, so the new one takes over now; when the output failed, on one opened again.</summary>
    private void FailWhileReplaced(AudioFailedEventArgs e)
    {
        if (e.Error is not (AudioError.DeviceLost or AudioError.OutputFailed))
        {
            FinishFade();
            return;
        }

        _afterFade = AfterFade.Nothing;
        if (OpenFile(_current.Path!) is not null) GoOnFromSilence();
        else _seekAfterFade = null;
    }

    private void OnDurationChanged(object? sender, TimeSpan duration)
    {
        var openId = Volatile.Read(ref _openId);
        TryPost(() =>
        {
            if (openId != _openId || !_current.HasPlayableFile) return;
            Publish(_current with { Duration = duration });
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

    [LoggerMessage(Level = LogLevel.Error, Message = "A playback command failed unexpectedly")]
    private static partial void LogCommandFailed(ILogger logger, Exception exception);
}
