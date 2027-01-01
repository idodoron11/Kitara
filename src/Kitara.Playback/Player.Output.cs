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

    /// <summary>How long an output has to go on asking for frames before a loss is over. A device that then stands still first takes what fills its buffer, which is far less.</summary>
    private static readonly TimeSpan SoundAfter = TimeSpan.FromSeconds(1);

    /// <summary>When the player looks at the output only after such a time, the computer slept or the player was busy, and it starts to watch anew.</summary>
    private static readonly TimeSpan LongestLook = TimeSpan.FromSeconds(1);

    private TimeSpan? _resumesAt; // where the file goes on that had to close, as there is no output
    private bool _isLate; // the disk holds up that file, which the engine still opens
    private bool _isResuming; // it is to play since Play was asked for, but has not begun: without an output it is paused again
    private LostOutput? _lost; // while it plays: a loss that is not over yet
    private long _triedAt; // to open an output, since then
    private long _wentOnAt; // with an output, since then
    private long _ticks, _tickedAt, _lookedAt; // of the output

    /// <param name="Since">When.</param>
    /// <param name="Why">What was reported; null when it only stopped taking sound.</param>
    private sealed record LostOutput(long Since, AudioFailedEventArgs? Why)
    {
        public bool IsReportedGone => Why?.Error == AudioError.DeviceLost;
    }

    /// <summary>A file is played or paused, but closed: it is opened again once there is an output.</summary>
    private bool IsWithoutOutput => _resumesAt is not null;

    /// <summary>A file is to play, and is opened with its output as soon as its disk lets it. So much is then the same as without an output: it waits at its place, and any command can change that.</summary>
    private bool IsOpening => IsWithoutOutput && _isLate;

    /// <summary>The chosen device plays, or is to; not the default one in its place.</summary>
    private bool IsOnChosenDevice => _engine.OutputDevice is not null && _engine.MissingDevice is null;

    public void SetOutputDevice(AudioDevice? device, bool isExclusive = false, FixedRate? fixedRate = null) => TryPost(() =>
    {
        var changesRate = _engine.FixedRate != fixedRate;
        if (changesRate)
        {
            KeepFromJoining();
            HoldCrossfade();
            _engine.FixedRate = fixedRate;
        }

        if (_engine.OutputDevice == device && _engine.OutputIsExclusive == isExclusive)
        {
            if (changesRate) GoOnWithFixedRate();
            return;
        }

        (_engine.OutputDevice, _engine.OutputIsExclusive) = (device, isExclusive);
        _outputChoice++;
        var wasStopped = _current.State == PlayerState.Stopped;
        (_missingDevice, _sharedFallback) = (null, null); // that was about another choice, as is the loss
        (_loss, _lost) = (null, null);
        if (!IsWithoutOutput) MoveOutputAsChosen();
        else if (_current.State == PlayerState.Playing) GoOnWithOutput(Fades.Cut);
        else Publish(_current);
        if (wasStopped) Publish(_current); // else that has been done, and a failure must not be told twice; before any file nothing was said about a device
    });

    /// <summary>
    /// Another fixed rate was chosen, and nothing starts by itself since. The device is opened again only when what plays has to have another rate. A file that fades out to
    /// its end doesn't need it: the one after it changes the rate itself.
    /// </summary>
    private void GoOnWithFixedRate()
    {
        var fadesToItsEnd = _fade is { Then: AfterFade.Close or AfterFade.Switch, Crossfade: null };
        if (_engine.NeedsOtherRate && !fadesToItsEnd) MoveOutputAsChosen();
        else LetStartAgain();
    }

    /// <summary><see cref="MoveOutput"/> because the user chose so, who is told when a paused file has no output then.</summary>
    private void MoveOutputAsChosen()
    {
        var wasPaused = _current.State == PlayerState.Paused;
        if (!MoveOutput() && wasPaused) SayWhyNothingPlays();
    }

    /// <summary>
    /// Before anything starts: when that is a start from stop, a device that was denied may be had exclusively by now, so that is forgotten. A skip, a file after one
    /// that ended or broke, and a resumed pause don't try it again, as each time would be a gap and maybe a message.
    /// </summary>
    /// <returns>The output is still open in shared mode instead, and has to be opened again.</returns>
    private bool PrepareNewStart()
    {
        if (!_startsAnew) return false;
        _startsAnew = false;
        var isInSharedMode = _engine.ExclusiveDenial is not null;
        _engine.TryExclusiveAgain();
        return isInSharedMode;
    }

    // On a thread of Audio's, and more often than there is a change: by the time this runs the output may have been opened anew.
    private void OnDefaultDeviceChanged(object? sender, EventArgs e) => TryPost(() =>
    {
        if (IsWithoutOutput && _current.State == PlayerState.Playing) GoOnWithOutput(Fades.Cut);
        else if (_engine.HasDefaultDeviceMoved && MoveOutput()) _lost = null; // that was about the device before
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

        LetStartAgain();
        WatchOutputAnew(_time.GetTimestamp());
        if (_current.IsPlayingOrPaused) Publish(_fade is null ? _current with { Position = _engine.Position } : _current);
        return true;
    }

    /// <summary>After <see cref="KeepFromJoining"/> and <see cref="HoldCrossfade"/>: what was to start by itself does again.</summary>
    private void LetStartAgain()
    {
        // Its time counts from here: a change of the output can have taken more than a fade may.
        if (_fade is not null)
        {
            var fade = _fade with { };
            EndFade();
            BeginFade(fade);
            if (IsCrossfadePending)
            {
                if (_engine.CanJoinPrepared) StartCrossfadeInTime(fade);
                else FadeInsteadOfCrossfade(_fades.Replace); // the output can't play both at their rates any more
            }
        }

        JoinWhenReady();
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
    /// The output takes no more sound. When the chosen device has gone, playback pauses. One that is still there is opened once more, as Windows asks for
    /// when the device's format was changed, for example; and what the default device played goes on with the one that takes its place.
    /// </summary>
    /// <param name="why">What was reported, which doesn't always tell a device that has gone from another failure; null when it only stopped taking sound.</param>
    private void LoseOutput(AudioFailedEventArgs? why)
    {
        _engine.TryExclusiveAgain(); // the device has to be opened again anyway, and may not be denied any more
        KeepFromJoining();
        HoldCrossfade();
        if (!_current.IsPlayingOrPaused)
        {
            EndFade();
            _engine.Close();
            return;
        }

        if (_current.State == PlayerState.Playing && _fade is null && _next is null && _engine.HasEnded)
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
        var isReportedGone = why?.Error == AudioError.DeviceLost;
        if (isOnChosen && (_engine.IsOutputDeviceGone || (isReportedGone && _lost is not null)))
        {
            LetGoOfOutput(PlaceToGoOn);
            PauseWithoutOutput(_engine.OutputDevice!.Name);
        }
        else if (_lost is null)
        {
            _lost = new LostOutput(_time.GetTimestamp(), why);
            if (_fade is null)
            {
                MoveOutput(); // with both files of a crossfade
            }
            else
            {
                LetGoOfOutput(PlaceToGoOn);
                GoOnWithOutput(Fades.Cut);
            }

            if (isOnChosen && _current.State == PlayerState.Playing && _engine.MissingDevice is not null)
            {
                // It went just now: another device is not to play instead.
                if (!IsWithoutOutput) LetGoOfOutput(PlaceToGoOn);
                _missingDevice = null;
                PauseWithoutOutput(_engine.OutputDevice!.Name);
            }
        }
        else if (isOnChosen || (why is not null && !isReportedGone && !_lost.IsReportedGone))
        {
            EndFade();
            _engine.Close();
            Fail(new PlayerError(why?.Error ?? AudioError.OutputFailed, _current.Path!, why?.Message ?? "The output device takes no sound."));
        }
        else
        {
            LetGoOfOutput(PlaceToGoOn); // that one was lost at once: not at once again
            _triedAt = _time.GetTimestamp();
            if (_time.GetElapsedTime(_lost.Since) >= DeviceLimit) PauseWithoutOutput(null);
        }
    }

    /// <summary>Closes the file and the output, to go on at <paramref name="position"/> later.</summary>
    private void LetGoOfOutput(TimeSpan position)
    {
        EndFade();
        _engine.Close();
        _engine.TryExclusiveAgain();
        _sharedFallback = null;
        (_resumesAt, _isLate) = (position, false);
        if (_next is { } next) (next.IsReady, next.Opening) = (false, null); // it is opened with the file
    }

    /// <summary>Opens the file again where it was and plays it, now or once its disk lets it. When there is no output for that, <see cref="DoWithoutOutput"/>.</summary>
    private void GoOnWithOutput(TimeSpan fadeIn) => GoOnWith(IsOpening ? _engine.FinishOpening() : OpenInEngine(_current.Path!), fadeIn);

    /// <summary>A file that its disk held up plays once it is there.</summary>
    private void FollowOpening()
    {
        if (!IsOpening) return;
        var opened = _engine.FinishOpening();
        if (!opened.IsOnItsWay) GoOnWith(opened, Fades.Cut);
    }

    /// <summary>The file that its disk holds up is not to play now: it is opened again when it is.</summary>
    private void StopOpening()
    {
        if (!IsOpening) return;
        (_isLate, _sharedFallback) = (false, null);
        _engine.DropPrepared();
    }

    private void GoOnWith(AudioOpenResult opened, TimeSpan fadeIn)
    {
        var path = _current.Path!;
        var position = _resumesAt!.Value;
        if (opened.IsOnItsWay)
        {
            _isResuming |= _current.State == PlayerState.Paused;
            Publish(_current with { State = PlayerState.Playing, Position = position });
            return;
        }

        _isLate = false;
        if (!opened.Succeeded)
        {
            if (opened.Error is AudioError.NoOutputDevice or AudioError.OutputFailed) DoWithoutOutput(opened.Error);
            else FailToOpen(path, opened);
            return;
        }

        _resumesAt = null;
        if (position > TimeSpan.Zero) _engine.Seek(position);
        OpenNext();
        var from = _engine.Position;
        var started = _engine.Play(from == TimeSpan.Zero ? TimeSpan.Zero : fadeIn); // as in ResumeFromSilence
        if (started != AudioError.None)
        {
            LetGoOfOutput(position);
            DoWithoutOutput(started);
            return;
        }

        _isResuming = false;
        WatchOutputAnew(_time.GetTimestamp());
        var duration = _current.Duration > TimeSpan.Zero ? _current.Duration : opened.File!.Duration;
        Publish(_current with { State = PlayerState.Playing, Position = from, Duration = duration });
    }

    /// <summary>
    /// No output could be opened or started for the file, which is closed. What is paused stays so at its place, whatever is wrong; the caller says why if somebody asked for an output
    /// (<see cref="SayWhyNothingPlays"/>). For what plays, a chosen device that is there but doesn't work is an error; else playback waits for one.
    /// </summary>
    private void DoWithoutOutput(AudioError why)
    {
        if (_isResuming)
        {
            Volatile.Write(ref _current, _current with { State = PlayerState.Paused }); // as it was before Play was asked for
            SayWhyNothingPlays();
        }
        else if (_current.State == PlayerState.Paused)
        {
            Publish(_current with { Position = _resumesAt!.Value });
        }
        else if (IsOnChosenDevice && _lost is not { IsReportedGone: true } && !_engine.IsOutputDeviceGone)
        {
            Fail(new PlayerError(why, _current.Path!, "The output device could not be opened."));
        }
        else if (IsOnChosenDevice)
        {
            PauseWithoutOutput(_engine.OutputDevice!.Name); // it went while it was opened
        }
        else
        {
            _triedAt = _time.GetTimestamp();
            _lost ??= new LostOutput(_triedAt, null);
        }
    }

    private void PauseWithoutOutput(string? device, bool isThere = false)
    {
        _loss = new OutputLoss(device, isThere);
        Publish(_current with { State = PlayerState.Paused, Position = _resumesAt!.Value });
    }

    /// <summary>After an attempt to resume, to move to the output that was chosen, or to open a file paused: when it is still paused without an output, that is because there is none that works.</summary>
    private void SayWhyNothingPlays()
    {
        if (IsWithoutOutput && _current.State == PlayerState.Paused)
            PauseWithoutOutput(IsOnChosenDevice ? _engine.OutputDevice!.Name : null, isThere: IsOnChosenDevice && !_engine.IsOutputDeviceGone);
    }

    /// <summary>While it plays: tries again when there is no output, for as long as that is worth it, and notices when the output has stopped by itself.</summary>
    private void WatchOutput()
    {
        if (_current.State != PlayerState.Playing || IsOpening) return;
        if (IsWithoutOutput)
        {
            if (_time.GetElapsedTime(_triedAt) < RetryInterval) return;
            var since = _lost?.Since ?? _triedAt;
            GoOnWithOutput(Fades.Cut);
            if (IsWithoutOutput && _current.State == PlayerState.Playing && _time.GetElapsedTime(since) >= DeviceLimit) PauseWithoutOutput(null);
            return;
        }

        if (HasStalled()) LoseOutput(null);
        else if (_time.GetElapsedTime(_wentOnAt, _tickedAt) >= SoundAfter) _lost = null;
    }

    /// <summary>From now on the output has the whole <see cref="StallLimit"/> to take frames, and <see cref="SoundAfter"/> to prove itself.</summary>
    private void WatchOutputAnew(long now) => _wentOnAt = _tickedAt = now;

    private bool HasStalled()
    {
        var ticks = _engine.OutputTicks;
        var now = _time.GetTimestamp();
        if (_time.GetElapsedTime(_lookedAt, now) > LongestLook) WatchOutputAnew(now);
        if (ticks != _ticks || ticks < 0) (_ticks, _tickedAt) = (ticks, now);
        _lookedAt = now;
        if (ticks < 0 || _time.GetElapsedTime(_tickedAt, now) < StallLimit) return false;
        _tickedAt = now;
        return true;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The output was lost while {Path} was open")]
    private static partial void LogOutputLost(ILogger logger, string path);
}
