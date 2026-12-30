using Kitara.Audio;
using Microsoft.Extensions.Logging;

namespace Kitara.Playback;

/// <summary>Which device plays, and what happens when it is lost.</summary>
public sealed partial class Player
{
    /// <summary>
    /// How long playback waits for a device to take the place of the default one that was lost. The system chooses it a moment after it has reported the loss;
    /// a display or a wireless device takes longer than that to be ready.
    /// </summary>
    private static readonly TimeSpan DeviceLimit = TimeSpan.FromSeconds(2);

    /// <summary>How often it tries, since not every system says when there is another. Between the tries it takes commands.</summary>
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMilliseconds(200);

    /// <summary>How long a started output may ask for no frames, which else it does about every 10 ms: from then on it is lost, though nobody said so.</summary>
    private static readonly TimeSpan StallLimit = TimeSpan.FromSeconds(3);

    /// <summary>When the player looks at the output only after such a time, the computer slept or the player was busy, and it starts to watch anew.</summary>
    private static readonly TimeSpan LongestLook = TimeSpan.FromSeconds(1);

    private TimeSpan? _resumesAt; // where the file goes on that had to close, as there is no output
    private long? _lostSince; // while it plays: a loss after which nothing has been heard yet
    private long _triedAt; // to open an output, since then
    private TimeSpan _wentOnAt; // after the loss; elsewhere once something is heard
    private long _ticks, _tickedAt, _lookedAt; // of the output

    /// <summary>A file is played or paused, but closed: it is opened again once there is an output.</summary>
    private bool IsWithoutOutput => _resumesAt is not null;

    /// <summary>The chosen device plays, or is to; not the default one in its place.</summary>
    private bool IsOnChosenDevice => _engine.OutputDevice is not null && _engine.MissingDevice is null;

    public void SetOutputDevice(AudioDevice? device) => TryPost(() =>
    {
        if (_engine.OutputDevice == device) return;
        _engine.OutputDevice = device;
        _missingDevice = null; // that was about another choice, as is the loss
        _loss = null;
        if (!IsWithoutOutput) MoveOutput();
        else if (_current.State == PlayerState.Playing) GoOnWithOutput(Fades.Cut);
        else Publish(_current);
    });

    // On a thread of Audio's, and more often than there is a change: by the time this runs the output may have been opened anew.
    private void OnDefaultDeviceChanged(object? sender, EventArgs e) => TryPost(() =>
    {
        if (IsWithoutOutput && _current.State == PlayerState.Playing) GoOnWithOutput(Fades.Cut);
        else if (_engine.HasDefaultDeviceMoved) MoveOutput();
    });

    /// <summary>
    /// Goes on with the device to play on now, wherever playback is: also in the middle of a fade, a seek or a
    /// crossfade, which then go on there. Nothing starts by itself meanwhile. False when there is no output any more, which is then dealt with.
    /// </summary>
    private bool MoveOutput()
    {
        KeepFromJoining();
        HoldCrossfade();
        var place = PlaceToGoOn;
        var moved = _engine.ReopenOutput();
        if (moved != AudioError.None)
        {
            if (_current.IsPlayingOrPaused)
            {
                LetGoOfOutput(place);
                DoWithoutOutput(moved);
            }
            else
            {
                EndFade();
                _engine.Close();
            }

            return false;
        }

        // Its time counts from here: the change can have taken more than a fade may.
        if (_fade is not null)
        {
            var fade = _fade with { };
            EndFade();
            BeginFade(fade);
            if (IsCrossfadePending) StartCrossfadeInTime(fade);
        }

        JoinWhenReady();
        _wentOnAt = _engine.Position;
        if (_current.IsPlayingOrPaused) Publish(_fade is null ? _current with { Position = _engine.Position } : _current);
        return true;
    }

    // ------------------------------------------------------------------ a lost output

    /// <summary>Where the snapshot's file goes on when what is heard now is over: a fade leads there, or it is there.</summary>
    private TimeSpan PlaceToGoOn => _fade switch
    {
        { SeekTo: { } position } => position,
        { Then: AfterFade.Switch } => TimeSpan.Zero,
        _ => _engine.Position,
    };

    /// <summary>
    /// The output takes no more sound. What the default device played goes on with the one that takes its place; the loss of the chosen one pauses.
    /// </summary>
    /// <param name="isGone">The system says that the device was lost. Else a chosen one that is still there is tried once more.</param>
    private void LoseOutput(bool isGone)
    {
        KeepFromJoining();
        HoldCrossfade();
        if (!_current.IsPlayingOrPaused)
        {
            EndFade();
            _engine.Close();
            return;
        }

        if (_fade is null && _next is null && _engine.HasEnded)
        {
            DoStop(hasEnded: true); // nothing is lost
            return;
        }

        LogOutputLost(_logger, _current.Path!);
        if (_current.State == PlayerState.Paused)
        {
            LetGoOfOutput(PlaceToGoOn);
            Publish(_current with { Position = _resumesAt!.Value });
            return;
        }

        var isOnChosen = IsOnChosenDevice;
        if (isOnChosen && (isGone || _engine.IsOutputDeviceGone))
        {
            LetGoOfOutput(PlaceToGoOn);
            PauseWithoutOutput(_engine.OutputDevice!.Name);
        }
        else if (_lostSince is null)
        {
            _lostSince = _time.GetTimestamp();
            if (_fade is null)
            {
                MoveOutput(); // with both files of a crossfade
            }
            else
            {
                LetGoOfOutput(PlaceToGoOn);
                GoOnWithOutput(Fades.Cut);
            }
        }
        else if (isOnChosen)
        {
            EndFade();
            _engine.Close();
            Fail(new PlayerError(AudioError.OutputFailed, _current.Path!, "The output device takes no sound."));
        }
        else
        {
            LetGoOfOutput(PlaceToGoOn); // that one was lost before anything was heard: not at once again
            _triedAt = _time.GetTimestamp();
            if (_time.GetElapsedTime(_lostSince.Value) >= DeviceLimit) PauseWithoutOutput(null);
        }
    }

    /// <summary>Closes the file and the output, to go on at <paramref name="position"/> later.</summary>
    private void LetGoOfOutput(TimeSpan position)
    {
        EndFade();
        _engine.Close();
        _resumesAt = position;
        if (_next is { } next) (next.IsReady, next.Opening) = (false, null); // it is opened with the file
    }

    /// <summary>Opens the file again where it was and plays it. When there is no output for that, <see cref="DoWithoutOutput"/>.</summary>
    private void GoOnWithOutput(TimeSpan fadeIn)
    {
        var path = _current.Path!;
        var position = _resumesAt!.Value;
        var opened = OpenInEngine(path);
        if (!opened.Succeeded)
        {
            if (opened.Error is AudioError.NoOutputDevice or AudioError.OutputFailed) DoWithoutOutput(opened.Error);
            else FailToOpen(path, opened);
            return;
        }

        if (position > TimeSpan.Zero) _engine.Seek(position);
        OpenNext();
        _wentOnAt = _engine.Position;
        var started = _engine.Play(_wentOnAt == TimeSpan.Zero ? TimeSpan.Zero : fadeIn); // as in ResumeFromSilence
        if (started != AudioError.None)
        {
            LetGoOfOutput(position);
            DoWithoutOutput(started);
            return;
        }

        Publish(_current with { State = PlayerState.Playing, Position = _wentOnAt });
    }

    /// <summary>No output could be opened or started for the file, which is closed. A chosen device that is there but doesn't work is an error; else playback waits for one or stays paused.</summary>
    private void DoWithoutOutput(AudioError why)
    {
        if (IsOnChosenDevice && !_engine.IsOutputDeviceGone)
        {
            Fail(new PlayerError(why, _current.Path!, "The output device could not be opened."));
        }
        else if (_current.State == PlayerState.Paused)
        {
            Publish(_current with { Position = _resumesAt!.Value });
        }
        else if (IsOnChosenDevice)
        {
            PauseWithoutOutput(_engine.OutputDevice!.Name); // it went while it was opened
        }
        else
        {
            _triedAt = _time.GetTimestamp();
            _lostSince ??= _triedAt;
        }
    }

    private void PauseWithoutOutput(string? device)
    {
        _loss = new OutputLoss(device);
        Publish(_current with { State = PlayerState.Paused, Position = _resumesAt!.Value });
    }

    /// <summary>After an attempt to resume: when it is still paused, that is because there is no output.</summary>
    private void SayWhyNothingPlays()
    {
        if (IsWithoutOutput && _current.State == PlayerState.Paused) PauseWithoutOutput(IsOnChosenDevice ? _engine.OutputDevice!.Name : null);
    }

    /// <summary>While it plays: tries again when there is no output, for as long as that is worth it, and notices when the output has stopped by itself.</summary>
    private void WatchOutput()
    {
        if (_current.State != PlayerState.Playing) return;
        if (IsWithoutOutput)
        {
            if (_time.GetElapsedTime(_triedAt) < RetryInterval) return;
            var since = _lostSince ?? _triedAt;
            GoOnWithOutput(Fades.Cut);
            if (IsWithoutOutput && _current.State == PlayerState.Playing && _time.GetElapsedTime(since) >= DeviceLimit) PauseWithoutOutput(null);
            return;
        }

        if (_lostSince is not null && _fade is null && _engine.Position != _wentOnAt) _lostSince = null;
        if (HasStalled()) LoseOutput(isGone: false);
    }

    private bool HasStalled()
    {
        var ticks = _engine.OutputTicks;
        var now = _time.GetTimestamp();
        if (ticks != _ticks || _time.GetElapsedTime(_lookedAt, now) > LongestLook) (_ticks, _tickedAt) = (ticks, now);
        _lookedAt = now;
        if (ticks < 0 || _time.GetElapsedTime(_tickedAt, now) < StallLimit) return false;
        _tickedAt = now;
        return true;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The output was lost while {Path} was open")]
    private static partial void LogOutputLost(ILogger logger, string path);
}
