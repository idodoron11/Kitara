using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Kitara.Audio;

/// <summary>Which device plays, and going on with another one.</summary>
public sealed partial class AudioEngine
{
    /// <summary>What the 5 ms to silence may take, with up to 90 ms until the device has played it: one that is gone never gets there, and must not hold anybody up.</summary>
    private static readonly TimeSpan SilenceLimit = TimeSpan.FromMilliseconds(200);

    /// <summary>How long a producer may wait for the disk with a file that only fades out, before that file isn't worth it.</summary>
    private static readonly TimeSpan FadingFileLimit = TimeSpan.FromMilliseconds(200);

    /// <summary>
    /// The waits for a device that is in use though only Kitara had it: Windows doesn't promise that it is free as soon as it is closed. Together they are as
    /// long as that is believed.
    /// </summary>
    private static readonly TimeSpan[] ReleaseWaits = [TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(40), TimeSpan.FromMilliseconds(150)];

    private static readonly TimeSpan ReleaseLimit = TimeSpan.FromMilliseconds(200);

    /// <summary>After waits in vain there are none for so long: one command can open the output several times.</summary>
    private static readonly TimeSpan NoWaits = TimeSpan.FromSeconds(1);

    private readonly TimeProvider _time;
    private readonly CancellationTokenSource _stopsWaiting = new();
    private string? _openId; // of the device that was opened last; null for the default one, which can be any
    private long? _releasedAt; // since when that is closed
    private long? _waitedInVainAt;

    private volatile AudioDevice? _exclusiveDevice; // the one that is open exclusively
    private ExclusiveDenial? _denial; // of the chosen device, since when it is only opened in shared mode
    private bool _isOnlyExclusive; // the missing device is there, but not for shared mode
    private readonly ConcurrentDictionary<(string DeviceId, int SampleRate), int> _ratesInstead = new(); // of those that a device refused

    public AudioDevice? OutputDevice
    {
        get;
        set
        {
            field = value;
            TryExclusiveAgain();
        }
    }

    public bool OutputIsExclusive
    {
        get;
        set
        {
            field = value;
            TryExclusiveAgain();
        }
    }

    public FixedRate? FixedRate
    {
        get;
        set
        {
            if (field == value) return;
            KeepFromJoining();
            field = value;
            if (_next is not { } next || HasRateFor(next)) return;
            _next = null;
            LetWaitForItsRate(next);
        }
    }

    public bool NeedsOtherRate => _file is { } file && !HasRateFor(file);

    public AudioDevice? MissingDevice { get; private set; }

    public ExclusiveDenial? ExclusiveDenial => MissingDevice is null ? _denial : null;

    public void TryExclusiveAgain() => _denial = null;

    public void BeginToClose() => _patience.BeginToClose();

    public void StopWaiting() => _stopsWaiting.Cancel();

    public bool HasDefaultDeviceMoved => _file is not null && _output.HasDefaultMoved;

    public bool HasMissingDeviceReturned => MissingDevice is { } missing && !(_isOnlyExclusive && _denial is not null) && _output.ListDevices() is { } devices && missing.FindIn(devices) is not null;

    public bool HasOutputFailed => _output.HasFailed;

    public bool IsOutputDeviceGone => OutputDevice is { } chosen && (_output.ListDevices() is not { } devices || chosen.FindIn(devices) is null);

    public long OutputTicks => _output.Ticks;

    /// <summary>The chosen device as the system has it now; null for the default one, also when the chosen one is missing.</summary>
    private AudioDevice? FindOutputDevice()
    {
        (MissingDevice, _isOnlyExclusive) = (null, false);
        if (OutputDevice is not { } chosen) return null;
        // Without a list nobody can say that it is missing: opening it tells.
        if (_output.ListDevices() is not { } devices) return chosen;
        if (chosen.FindIn(devices) is { } found) return found;
        MissingDevice = chosen;
        LogDeviceMissing(_logger, chosen.Name, chosen.Id);
        return null;
    }

    /// <summary>The rate that a file is to have exclusively, which the device can refuse.</summary>
    private static int WishedRateFor(int fileRate, FixedRate? fixedRate) => fixedRate?.For(fileRate) ?? fileRate;

    /// <summary>The rate that a device runs at for a file, when it is open exclusively.</summary>
    private int ExclusiveRateFor(AudioDevice device, int fileRate, FixedRate? fixedRate)
    {
        var wished = WishedRateFor(fileRate, fixedRate);
        return _ratesInstead.GetValueOrDefault((device.Id, wished), wished);
    }

    /// <summary>Gives the rate at which the output, as it is open now, is to run for a file of a rate. For any thread.</summary>
    private Func<int, int> RateForFiles()
    {
        var (device, rate, fixedRate) = (_exclusiveDevice, _sampleRate, FixedRate);
        return device is null ? _ => rate : fileRate => ExclusiveRateFor(device, fileRate, fixedRate);
    }

    /// <summary>The file can play without the output being opened again.</summary>
    private bool HasRateFor(OpenedFile file) => RateForFiles()(file.Info.SampleRate) == _sampleRate;

    /// <summary>Opens the output for a file: exclusively at its rate or the fixed one, if that is wished and possible, else in shared mode, also when the device only turns out to deny it. One that shared mode doesn't have is then missing.</summary>
    private AudioOutputResult OpenOutput(AudioDevice? device, int fileRate, Func<AudioDevice?, int, bool, AudioOutputResult> open)
    {
        var exclusiveDevice = OutputIsExclusive && _output.SupportsExclusive && _denial is null ? device : null;
        var output = exclusiveDevice is null ? OpenShared(ref device, open) : OpenOnceFree(exclusiveDevice, () => open(exclusiveDevice, ExclusiveRateFor(exclusiveDevice, fileRate, FixedRate), true));
        if (exclusiveDevice is not null && DenialIn(output) is { } denial)
        {
            LogExclusiveDenied(_logger, exclusiveDevice.Name, denial);
            exclusiveDevice = null;
            output = OpenShared(ref device, open);
            if (output.Succeeded) _denial = denial;
        }

        if (!output.Succeeded) return output;
        _exclusiveDevice = exclusiveDevice;
        _openId = device?.Id;
        var rate = output.Format.SampleRate;
        LogOutputOpened(_logger, rate, output.Format.Channels, exclusiveDevice is null ? "shared" : "exclusive");
        var wished = WishedRateFor(fileRate, FixedRate);
        if (exclusiveDevice is not null && rate != wished && _ratesInstead.TryAdd((exclusiveDevice.Id, wished), rate))
            LogRateRefused(_logger, exclusiveDevice.Name, wished, rate);
        return output;
    }

    /// <param name="device">Becomes null, the default device, when shared mode doesn't have this one.</param>
    private AudioOutputResult OpenShared(ref AudioDevice? device, Func<AudioDevice?, int, bool, AudioOutputResult> open)
    {
        var output = open(device, 0, false);
        if (device is null || output.Error != AudioOutputError.NotShared) return output;
        LogNotShared(_logger, device.Name, device.Id);
        (MissingDevice, _isOnlyExclusive, device) = (OutputDevice, true, null);
        return open(null, 0, false);
    }

    /// <summary>Opens a device exclusively, and again a few times if it is in use just after Kitara itself had it.</summary>
    private AudioOutputResult OpenOnceFree(AudioDevice device, Func<AudioOutputResult> open)
    {
        var wasOurs = _output.Format != default || (_releasedAt is { } released && _time.GetElapsedTime(released) < ReleaseLimit);
        var output = open();
        if (!wasOurs || (_openId is not null && _openId != device.Id) || (_waitedInVainAt is { } waited && _time.GetElapsedTime(waited) < NoWaits)) return output;
        foreach (var wait in ReleaseWaits)
        {
            if (output.Error != AudioOutputError.DeviceInUse) return output;
            try
            {
                Task.Delay(wait, _time, _stopsWaiting.Token).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                return output;
            }

            output = open();
        }

        if (output.Error == AudioOutputError.DeviceInUse) _waitedInVainAt = _time.GetTimestamp();
        return output;
    }

    private void CloseOutput()
    {
        var wasOpen = _output.Format != default;
        _output.Close();
        if (wasOpen) _releasedAt = _time.GetTimestamp(); // closing can take long itself
    }

    private static ExclusiveDenial? DenialIn(AudioOutputResult opened) => opened.Error switch
    {
        AudioOutputError.DeviceInUse => Audio.ExclusiveDenial.InUse,
        AudioOutputError.ExclusiveRefused => Audio.ExclusiveDenial.Refused,
        _ => null,
    };

    private void WaitForSilence()
    {
        _output.Silence();
        SpinWait.SpinUntil(() => _output.IsSilenced, SilenceLimit);
    }

    /// <summary>
    /// Waits, before the output stops or closes, until the device has played what it holds, which else is lost: the end of
    /// a fade, so that it clicks, or of a file. How long that takes is the output's to know. An output that has no time of its own takes
    /// nothing meanwhile, so there is no point in it; but one that is open exclusively acts as a device in this.
    /// </summary>
    private void LetDevicePlayOut()
    {
        if (_isRunning && (_exclusiveDevice is not null || _output.Ticks >= 0)) WaitForSilence();
    }

    /// <summary>Opens the output again at the rate of the prepared file and puts that in the place of the open one. What the output took of this is heard to its end.</summary>
    private AudioError SwitchAtItsRate()
    {
        var (old, next) = (_file!, _loading!.Take()!);
        _loading = null;
        DropFading();
        LeaveFile(old);
        lock (_positionLock) _heldPosition = PositionIn(old);
        WaitForSilence();
        _isRunning = false;
        var output = OpenOutput(_exclusiveDevice, next.Info.SampleRate, (device, rate, isExclusive) => _output.Reopen(device, rate, isExclusive));
        if (!output.Succeeded)
        {
            LogReopenFailed(_logger, output.Error);
            LeaveFile(next);
            CloseAll();
            return ErrorOf(output);
        }

        _sampleRate = output.Format.SampleRate;
        Array.Clear(_written);
        PutInDeck(next, isUrgent: true);
        MakeNextTheOpenFile(playNow: true);
        lock (_positionLock) _heldPosition = null;
        lock (_lengthLock)
        {
            // It was to join once, and nobody was told what was counted meanwhile.
            if (next.WaitsToJoin && next.IsLengthCounted && !next.Info.DurationEstimated) DurationChanged?.Invoke(this, next.Info);
            next.WaitsToJoin = false;
        }

        return AudioError.None;
    }

    public AudioError ReopenOutput()
    {
        if (_file is null) return AudioError.None;
        KeepFromJoining();
        var file = _file;
        var wasRunning = _isRunning;

        // All that can take a while comes first: what is in the decks still plays.
        var device = FindOutputDevice();
        _next?.StopReading();
        file.Producer.MakeWay(_patience);
        var fading = TakeOverFading();

        WaitForSilence();
        lock (_positionLock) _heldPosition = PositionIn(file); // of every frame that the device has taken; nobody waits for the next one
        var fadingPosition = fading is null ? default : PositionIn(fading);
        TimeSpan? place = file.Place is { } sought ? TimeAt(sought.Frame) : null;
        file.DropPlace();

        var output = OpenOutput(device, file.Info.SampleRate, (found, rate, isExclusive) => _output.Reopen(found, rate, isExclusive));
        if (!output.Succeeded)
        {
            LogReopenFailed(_logger, output.Error);
            if (fading is not null)
            {
                CloseFile(fading);
                fading.LeaveDeck();
            }

            CloseAll();
            return ErrorOf(output);
        }

        _sampleRate = output.Format.SampleRate;
        Array.Clear(_written);
        GoOnAtNewRate(file, _heldPosition.Value);
        lock (_positionLock) _heldPosition = null;
        if (place is { } there) FindPlace(file, there, FramesIn(there));
        if (fading is not null)
        {
            GoOnAtNewRate(fading, fadingPosition);
            _fileThreads.Add(fading.Producer.Thread!);
        }

        if (_next is { } next)
        {
            if (HasRateFor(next))
            {
                // It has time until it is heard, so its disk holds up nobody.
                (next.StartFrame, next.StartWritten) = (0, 0);
                next.ReadAgain(_sampleRate);
                next.Producer.Start(next.Producer.OpenAgain);
            }
            else
            {
                _next = null;
                LetWaitForItsRate(next);
            }
        }

        return wasRunning ? Transport(_output.Start, LogStarted) : AudioError.None;
    }

    /// <summary>A file that was in its deck waits, out of it, until the output changes its rate for it.</summary>
    private void LetWaitForItsRate(OpenedFile next)
    {
        (next.StartFrame, next.StartWritten) = (0, 0);
        next.ReadAgain(_sampleRate); // once it is to be heard
        _loading = new Loading(next.Path);
        _loading.Finish(new AudioOpenResult(AudioError.None, next.Info, null), next);
    }

    /// <summary>The file still heard beside the open one, with its producer stopped. One that is late with that isn't heard on the other device.</summary>
    private OpenedFile? TakeOverFading()
    {
        if (_fading is not { HasLeftDeck: false } fading) return null;
        if (fading.Producer.TryHandOver(FadingFileLimit)) return fading;
        _output.EndOverlap();
        fading.LeaveDeck();
        _fading = null;
        return null;
    }

    /// <summary>Has the file go on from the position, with its first frames in its deck, which is empty, unless the disk holds them up.</summary>
    private void GoOnAtNewRate(OpenedFile file, TimeSpan position)
    {
        lock (_positionLock) (file.StartFrame, file.StartWritten) = (FramesIn(position), 0);
        file.Producer = file.Producer.AtRate(_sampleRate);
        file.Producer.GoOnFrom(position, _patience);
    }

    /// <summary>Where the output is in a file.</summary>
    private TimeSpan PositionIn(OpenedFile file) => TimeAt(FrameIn(file));

    /// <summary>The frame of the file that the output is at. Before the consumer applies a flush it is still in the frames written before it.</summary>
    private long FrameIn(OpenedFile file) => file.StartFrame + Math.Max(0, _output.ReadPosition(file.Deck) - file.StartWritten);

    /// <summary>When a frame begins, rounded up, so that <see cref="FramesIn"/> gives the same frame again.</summary>
    private TimeSpan TimeAt(long frame) => new((long)((((Int128)frame * TimeSpan.TicksPerSecond) + _sampleRate - 1) / _sampleRate));

    [LoggerMessage(Level = LogLevel.Warning, Message = "The output device {Name} ({Id}) was not found; the default device is used")]
    private static partial void LogDeviceMissing(ILogger logger, string name, string id);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Shared mode has no device that is known to be {Name} ({Id}); the default device is used")]
    private static partial void LogNotShared(ILogger logger, string name, string id);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Name} refuses {Wished} Hz; files are resampled to {Rate} Hz instead")]
    private static partial void LogRateRefused(ILogger logger, string name, int wished, int rate);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Name} can't be had exclusively ({Denial}); shared mode is tried instead")]
    private static partial void LogExclusiveDenied(ILogger logger, string name, ExclusiveDenial denial);

    [LoggerMessage(Level = LogLevel.Error, Message = "The output could not go on with another device: {Error}")]
    private static partial void LogReopenFailed(ILogger logger, AudioOutputError error);
}
