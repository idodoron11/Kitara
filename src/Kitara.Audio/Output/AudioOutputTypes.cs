namespace Kitara.Audio;

/// <summary>An interleaved f32 output format. A sample rate of 0 in a request means the device's own rate.</summary>
/// <param name="IsExclusive">No other program can use the device meanwhile: it runs at the rate asked for, or else at its own, and gets every frame as it was written.</param>
public readonly record struct AudioFormat(int SampleRate, int Channels, bool IsExclusive = false);

/// <summary>An output device of this computer.</summary>
/// <param name="Id">The system's own identifier; an empty one is that of no device.</param>
/// <param name="Name">What the system shows the user. Two devices can have the same.</param>
public sealed record AudioDevice(string Id, string Name)
{
    /// <summary>Whether a device of this system can be opened exclusively.</summary>
    public static bool SupportsExclusive => OperatingSystem.IsWindows();

    /// <summary>
    /// The one of <paramref name="devices"/> that this one, saved earlier, now is: the one with its identifier,
    /// also under another name; else, since an identifier can change, the first with its name. Null when it isn't there.
    /// </summary>
    public AudioDevice? FindIn(IReadOnlyList<AudioDevice> devices) =>
        devices.FirstOrDefault(device => device.Id == Id) ?? devices.FirstOrDefault(device => device.Name == Name);

    /// <summary>
    /// Reads which devices the system has now. It can take a while, so it is nothing for a UI thread, but it
    /// disturbs nothing that plays. Empty when the system has none or doesn't say.
    /// </summary>
    public static AudioDeviceList List() => NativeAudioOutput.ListDevices(
        (devices, capacity) => { unsafe { return NativeMethods.ka_list_devices(NativeMethods.BackendDevice, (NativeMethods.Device*)devices, capacity); } }) ?? AudioDeviceList.Empty;
}

/// <summary>The output devices the system has.</summary>
/// <param name="Default">The one of them that is the system's default one; null when there is none or the system doesn't say.</param>
public sealed record AudioDeviceList(IReadOnlyList<AudioDevice> Devices, AudioDevice? Default)
{
    public static AudioDeviceList Empty { get; } = new([], null);
}

public enum AudioOutputError
{
    None,
    NoOutputDevice,
    DeviceLost,
    DeviceFailed,
    FormatUnsupported,

    /// <summary>It is there, but another program uses it, so it can't be opened exclusively now.</summary>
    DeviceInUse,

    /// <summary>It is there, but can't be opened exclusively: that is not allowed, it takes no format that Kitara has, or it failed. Shared mode may work.</summary>
    ExclusiveRefused,

    NotOpen,
}

/// <summary>Why a device that is there can't be had exclusively.</summary>
public enum ExclusiveDenial
{
    /// <summary>Another program uses it.</summary>
    InUse,

    /// <summary>That is not allowed, it takes no format that Kitara has, or it failed.</summary>
    Refused,
}

/// <summary>The typed result of an output operation.</summary>
public readonly record struct AudioOutputResult(AudioOutputError Error, AudioFormat Format = default)
{
    public bool Succeeded => Error == AudioOutputError.None;
}

public sealed class AudioOutputErrorEventArgs(AudioOutputError error, string message) : EventArgs
{
    public AudioOutputError Error { get; } = error;

    public string Message { get; } = message;
}
