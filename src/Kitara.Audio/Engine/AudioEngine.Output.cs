using Microsoft.Extensions.Logging;

namespace Kitara.Audio;

/// <summary>Which device plays, and going on with another one.</summary>
public sealed partial class AudioEngine
{
    /// <summary>What the 5 ms to silence may take: a device that is gone never gets there, and must not hold anybody up.</summary>
    private static readonly TimeSpan SilenceLimit = TimeSpan.FromMilliseconds(100);

    /// <summary>How long a producer may wait for the disk with a file that only fades out, before that file isn't worth it.</summary>
    private static readonly TimeSpan FadingFileLimit = TimeSpan.FromMilliseconds(200);

    public AudioDevice? OutputDevice { get; set; }

    public AudioDevice? MissingDevice { get; private set; }

    public bool HasDefaultDeviceMoved => _file is not null && _output.HasDefaultMoved;

    public bool HasMissingDeviceReturned => MissingDevice is { } missing && _output.ListDevices() is { } devices && missing.FindIn(devices) is not null;

    public bool HasOutputFailed => _output.HasFailed;

    public bool IsOutputDeviceGone => OutputDevice is { } chosen && (_output.ListDevices() is not { } devices || chosen.FindIn(devices) is null);

    public long OutputTicks => _output.Ticks;

    /// <summary>The chosen device as the system has it now; null for the default one, also when the chosen one is missing.</summary>
    private AudioDevice? FindOutputDevice()
    {
        MissingDevice = null;
        if (OutputDevice is not { } chosen) return null;
        // Without a list nobody can say that it is missing: opening it tells.
        if (_output.ListDevices() is not { } devices) return chosen;
        if (chosen.FindIn(devices) is { } found) return found;
        MissingDevice = chosen;
        LogDeviceMissing(_logger, chosen.Name, chosen.Id);
        return null;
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
        file.Producer.StopAndJoin();
        var fading = TakeOverFading();

        _output.Silence();
        SpinWait.SpinUntil(() => _output.IsSilenced, SilenceLimit);
        lock (_positionLock) _heldPosition = PositionIn(file); // of every frame that the device has taken; nobody waits for the next one
        var fadingPosition = fading is null ? default : PositionIn(fading);
        var place = _place is null ? default : TimeAt(_place.Frame);

        var output = _output.Reopen(device);
        if (!output.Succeeded)
        {
            LogReopenFailed(_logger, output.Error);
            if (fading is not null)
            {
                CloseFile(fading);
                fading.LeaveDeck();
            }

            Close();
            return ErrorOf(output);
        }

        LogOutputOpened(_logger, output.Format.SampleRate, output.Format.Channels);
        _sampleRate = output.Format.SampleRate;
        Array.Clear(_written);
        GoOnAtNewRate(file, _heldPosition.Value);
        lock (_positionLock) _heldPosition = null;
        if (_place is not null)
        {
            _place = new PreparedPlace(new Producer(this, file, _sampleRate), FramesIn(place));
            _place.Producer.SeekAndDecode(place);
        }

        if (fading is not null)
        {
            GoOnAtNewRate(fading, fadingPosition);
            fading.Producer.Start();
            _fileThreads.Add(fading.Producer.Thread!);
        }

        file.Producer.Start();
        if (_next is { } next)
        {
            // It has time until it is heard, so its disk holds up nobody.
            (next.StartFrame, next.StartWritten) = (0, 0);
            next.ReadAgain(_sampleRate);
            next.Producer.Start(opensAgain: true);
        }

        return wasRunning ? Transport(_output.Start, LogStarted) : AudioError.None;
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

    /// <summary>Puts the first frames from the position on in the deck of the file, which is empty.</summary>
    private void GoOnAtNewRate(OpenedFile file, TimeSpan position)
    {
        lock (_positionLock) (file.StartFrame, file.StartWritten) = (FramesIn(position), 0);
        file.Producer = file.Producer.AtRate(_sampleRate);
        file.Producer.GoOnFrom(position);
    }

    /// <summary>Where the output is in a file.</summary>
    private TimeSpan PositionIn(OpenedFile file) =>
        TimeAt(file.StartFrame + Math.Max(0, _output.ReadPosition(file.Deck) - file.StartWritten));

    /// <summary>When a frame begins, rounded up, so that <see cref="FramesIn"/> gives the same frame again.</summary>
    private TimeSpan TimeAt(long frame) => new((long)((((Int128)frame * TimeSpan.TicksPerSecond) + _sampleRate - 1) / _sampleRate));

    [LoggerMessage(Level = LogLevel.Warning, Message = "The output device {Name} ({Id}) was not found; the default device is used")]
    private static partial void LogDeviceMissing(ILogger logger, string name, string id);

    [LoggerMessage(Level = LogLevel.Error, Message = "The output could not go on with another device: {Error}")]
    private static partial void LogReopenFailed(ILogger logger, AudioOutputError error);
}
