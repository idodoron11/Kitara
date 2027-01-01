namespace Kitara.Audio;

/// <summary>
/// An output with no device: the caller of <see cref="Drain"/> is the consumer and can take frames
/// as fast as it likes. For tests. It can act as several devices (<see cref="Devices"/>); without any it
/// runs at 48000 when it is opened with a sample rate of 0.
/// </summary>
public sealed class CaptureAudioOutput() : NativeAudioOutput(NativeMethods.BackendCapture)
{
    private readonly Lock _devicesLock = new();
    private IReadOnlyList<CaptureDevice>? _devices; // null: it is a device without a name
    private CaptureDevice? _default, _open;
    private bool _isOpenedAsDefault;

    /// <summary>The devices it acts as now, of which the first is the system's default one until <see cref="SimulateDefaultDevice"/>. Nobody is told when they change.</summary>
    public IReadOnlyList<CaptureDevice> Devices
    {
        get
        {
            lock (_devicesLock) return _devices ?? [];
        }
        set
        {
            lock (_devicesLock)
            {
                _devices = value;
                if (_default is null || !value.Contains(_default)) _default = value.FirstOrDefault();
            }
        }
    }

    /// <summary>The one of <see cref="Devices"/> it was opened on last.</summary>
    public CaptureDevice? OpenDevice
    {
        get
        {
            lock (_devicesLock) return _open;
        }
    }

    /// <summary>From here on it is a system on which no device can be opened exclusively.</summary>
    public void ActAsSystemWithoutExclusive() => SupportsExclusive = false;

    /// <summary>Whether the system fails to say which devices it has. They can be opened all the same.</summary>
    public bool FailsToList { get; set; }

    public override IReadOnlyList<AudioDevice>? ListDevices() => FailsToList ? null : [.. Devices.Select(device => device.Device)];

    public override bool HasDefaultMoved
    {
        get
        {
            lock (_devicesLock) return Format.Channels != 0 && _isOpenedAsDefault && _open != _default;
        }
    }

    /// <summary>What a device that asks for frames counts up; negative, as at first, while nobody is to look at that.</summary>
    public long SimulatedTicks { get; set; } = -1;

    public override long Ticks => SimulatedTicks;

    /// <summary>
    /// Behaves as if the user unplugged one of <see cref="Devices"/>: it isn't there any more, and an output that is open on it is lost. If it was the
    /// default one, that is <paramref name="nextDefault"/> from then on, but nobody is told; null for none.
    /// </summary>
    public void SimulateUnplugged(CaptureDevice device, CaptureDevice? nextDefault = null)
    {
        bool isOpen;
        lock (_devicesLock)
        {
            _devices = [.. Devices.Where(other => other != device)];
            if (_default == device) _default = nextDefault;
            isOpen = Format.Channels != 0 && _open == device;
        }

        if (isOpen) SimulateDeviceLost("It was unplugged.");
    }

    /// <summary>Behaves as if the user made another of <see cref="Devices"/> the system's default one.</summary>
    public void SimulateDefaultDevice(CaptureDevice device)
    {
        lock (_devicesLock) _default = device;
        Raise(NativeMethods.EventDefaultChanged, null);
    }

    private protected override AudioOutputError FindDevice(AudioDevice? device, bool isExclusive, ref int sampleRate)
    {
        CaptureDevice? found;
        lock (_devicesLock)
        {
            if (_devices is null && device is null) return AudioOutputError.None;
            found = device is null ? _default : _devices?.FirstOrDefault(other => other.Device.Id == device.Id);
            if (found is null) return AudioOutputError.NoOutputDevice;
            if (!isExclusive && sampleRate != 0 && sampleRate != found.SampleRate) return AudioOutputError.FormatUnsupported;
        }

        found.Opening?.Invoke();
        if (found.FailsToOpen) return AudioOutputError.NoOutputDevice;
        if (!isExclusive && found.IsNotShared) return AudioOutputError.NotShared;
        if (isExclusive && (found.IsInUse || found.IsTaken)) return AudioOutputError.DeviceInUse;
        if (found.IsTaken) return AudioOutputError.NoOutputDevice;
        if (isExclusive && found.RefusesExclusive) return AudioOutputError.ExclusiveRefused;
        if (!isExclusive || sampleRate == 0 || found.ExclusiveRates?.Contains(sampleRate) == false) sampleRate = found.SampleRate;
        lock (_devicesLock) (_open, _isOpenedAsDefault) = (found, device is null);
        return AudioOutputError.None;
    }

    /// <summary>Takes up to as many whole frames as fit in <paramref name="destination"/>.</summary>
    /// <returns>Frames taken; 0 while stopped, as a stopped device would.</returns>
    public unsafe int Drain(Span<float> destination)
    {
        var channels = Format.Channels;
        if (Handle == 0 || channels == 0) return 0;
        fixed (float* frames = destination)
            return (int)NativeMethods.ka_output_capture_drain(Handle, frames, (uint)(destination.Length / channels));
    }

    /// <summary>As <see cref="Drain(Span{float})"/>, for an output that is open exclusively: the integers that the device gets.</summary>
    public unsafe int Drain(Span<int> destination)
    {
        var channels = Format.Channels;
        if (Handle == 0 || channels == 0) return 0;
        fixed (int* frames = destination)
            return (int)NativeMethods.ka_output_capture_drain_s32(Handle, frames, (uint)(destination.Length / channels));
    }

    /// <summary>Behaves as if the device disappeared: stops consuming and raises <see cref="NativeAudioOutput.DeviceLost"/>.</summary>
    public void SimulateDeviceLost(string message) => Raise(NativeMethods.EventDeviceLost, message);

    /// <summary>Raises <see cref="NativeAudioOutput.Error"/> as a backend error would.</summary>
    public void SimulateError(string message) => Raise(NativeMethods.EventError, message);

    private void Raise(uint events, string? message)
    {
        if (Handle != 0) NativeMethods.ka_output_capture_raise(Handle, events, message);
    }
}

/// <summary>A device that <see cref="CaptureAudioOutput"/> acts as.</summary>
/// <param name="SampleRate">Its own, which it always runs at in shared mode.</param>
/// <param name="FailsToOpen">It is there, but cannot be opened.</param>
/// <param name="Opening">Runs while it opens, on the thread that opens it: a slow device takes its time here.</param>
public sealed record CaptureDevice(AudioDevice Device, int SampleRate, bool FailsToOpen = false, Action? Opening = null)
{
    /// <summary>What it takes when it is opened exclusively; null for every rate.</summary>
    public IReadOnlyCollection<int>? ExclusiveRates { get; init; }

    /// <summary>Another program uses it, so it can't be opened exclusively.</summary>
    public bool IsInUse { get; init; }

    /// <summary>Another program has it exclusively, so it can't be opened at all.</summary>
    public bool IsTaken { get; init; }

    /// <summary>It can't be opened exclusively at all.</summary>
    public bool RefusesExclusive { get; init; }

    /// <summary>It is there for exclusive mode only, as a card on Linux that the sound server has no output for.</summary>
    public bool IsNotShared { get; init; }
}
