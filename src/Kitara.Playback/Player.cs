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

    private readonly IAudioEngine _engine;
    private readonly ILogger<Player> _logger;
    private readonly BlockingCollection<Action> _queue = new();
    private readonly Thread _thread;
    private PlayerSnapshot _current = PlayerSnapshot.Empty;
    private long _lastPositionUpdate;
    private int _openGeneration; // bumped on Playback's thread each time the engine opens a file

    public Player(IAudioEngine engine, ILogger<Player> logger)
    {
        _engine = engine;
        _logger = logger;
        _engine.Ended += OnEnded;
        _engine.Failed += OnFailed;
        _engine.DurationChanged += OnDurationChanged;
        _thread = new Thread(Run) { IsBackground = true, Name = ThreadName };
        _thread.Start();
    }

    public PlayerSnapshot Current => Volatile.Read(ref _current);

    public event EventHandler<PlayerSnapshot>? Changed;

    public Task OpenAsync(string path)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!TryPost(() =>
            {
                try { OpenAndPlay(path); }
                finally { done.SetResult(); }
            }))
            done.SetResult();
        return done.Task;
    }

    public void Play() => TryPost(DoPlay);

    public void Pause() => TryPost(DoPause);

    public void TogglePlayPause() => TryPost(() =>
    {
        if (_current.State == PlayerState.Playing) DoPause();
        else DoPlay();
    });

    public void Stop() => TryPost(DoStop);

    public void Seek(TimeSpan position) => TryPost(() => DoSeek(position));

    public void Dispose()
    {
        if (_queue.IsAddingCompleted) return;
        _engine.Ended -= OnEnded;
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

    private void OpenAndPlay(string path)
    {
        // From here on, what the Audio threads report (a failure, a length) belongs to this file;
        // a report read before (the previous file's, queued behind this open) is stale.
        Interlocked.Increment(ref _openGeneration);
        var opened = _engine.Open(path);
        if (!opened.Succeeded)
        {
            Fail(new PlayerError(opened.Error, path, opened.Message ?? opened.Error.ToString()));
            return;
        }
        var duration = opened.File!.Duration;
        var started = _engine.Play();
        if (started != AudioError.None)
        {
            _engine.Close();
            Fail(new PlayerError(started, path, "The output device could not be started."));
            return;
        }
        LogPlaying(_logger, path);
        Publish(new PlayerSnapshot(PlayerState.Playing, path, duration, TimeSpan.Zero, null));
    }

    private void DoPlay()
    {
        switch (_current.State)
        {
            case PlayerState.Paused:
                var resumed = _engine.Play();
                if (resumed != AudioError.None)
                {
                    _engine.Close();
                    Fail(new PlayerError(resumed, _current.Path!, "The output device could not be started."));
                    return;
                }
                Publish(_current with { State = PlayerState.Playing, Position = _engine.Position });
                break;
            case PlayerState.Stopped when _current.Path is not null && _current.LastError is null:
                OpenAndPlay(_current.Path); // from the start
                break;
        }
    }

    private void DoPause()
    {
        if (_current.State != PlayerState.Playing) return;
        _engine.Pause();
        Publish(_current with { State = PlayerState.Paused, Position = _engine.Position });
    }

    private void DoStop()
    {
        if (_current.State is not (PlayerState.Playing or PlayerState.Paused)) return;
        _engine.Close();
        Publish(_current with { State = PlayerState.Stopped, Position = TimeSpan.Zero });
    }

    private void DoSeek(TimeSpan position)
    {
        if (_current.State is not (PlayerState.Playing or PlayerState.Paused)) return;
        if (position < TimeSpan.Zero) position = TimeSpan.Zero;
        // A zero duration means unknown: the engine then stops at the real end (a seek past it ends the track).
        if (_current.Duration > TimeSpan.Zero && position > _current.Duration) position = _current.Duration;
        _engine.Seek(position);
        LogSeek(_logger, position);
        Publish(_current with { Position = position });
    }

    private void UpdatePosition()
    {
        var position = _engine.Position;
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
        _lastPositionUpdate = Stopwatch.GetTimestamp();
        Volatile.Write(ref _current, snapshot);
        Changed?.Invoke(this, snapshot);
    }

    // ------------------------------------------------------------------ Audio's threads

    // A seek, stop or open queued before this runs makes the Ended stale: HasEnded then says false.
    private void OnEnded(object? sender, EventArgs e) => TryPost(() =>
    {
        if (_engine.HasEnded) DoStop();
    });

    private void OnFailed(object? sender, AudioFailedEventArgs e)
    {
        var generation = Volatile.Read(ref _openGeneration);
        TryPost(() => DoFail(generation, e));
    }

    private void DoFail(int generation, AudioFailedEventArgs e)
    {
        if (generation != _openGeneration) return;
        if (_current.Path is null || _current.State is not (PlayerState.Playing or PlayerState.Paused)) return;
        _engine.Close();
        Fail(new PlayerError(e.Error, _current.Path, e.Message));
    }

    private void OnDurationChanged(object? sender, TimeSpan duration)
    {
        var generation = Volatile.Read(ref _openGeneration);
        TryPost(() =>
        {
            if (generation != _openGeneration || _current.Path is null || _current.LastError is not null) return;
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
