namespace Kitara.Audio;

/// <summary>An interleaved f32 output format. A sample rate of 0 in a request means the device's own rate.</summary>
public readonly record struct AudioFormat(int SampleRate, int Channels);

/// <summary>An output device of this computer.</summary>
/// <param name="Id">The system's own identifier; an empty one is that of no device.</param>
/// <param name="Name">What the system shows the user. Two devices can have the same.</param>
public sealed record AudioDevice(string Id, string Name)
{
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
    public static IReadOnlyList<AudioDevice> List() => NativeAudioOutput.ListDevices(
        (devices, capacity) => { unsafe { return NativeMethods.ka_list_devices(NativeMethods.BackendDevice, (NativeMethods.Device*)devices, capacity); } }) ?? [];
}

public enum AudioOutputError
{
    None,
    NoOutputDevice,
    DeviceLost,
    DeviceFailed,
    FormatUnsupported,
    NotOpen,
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
