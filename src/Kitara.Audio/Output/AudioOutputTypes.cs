namespace Kitara.Audio;

/// <summary>An interleaved f32 output format. A sample rate of 0 in a request means the device's own rate.</summary>
/// <param name="IsExclusive">No other program can use the device meanwhile: it runs at the rate asked for, or else at its own, and gets every frame as it was written.</param>
public readonly record struct AudioFormat(int SampleRate, int Channels, bool IsExclusive = false);

/// <summary>One sample rate to send files at, whatever their own is, for equipment that needs it.</summary>
/// <param name="OnlyFromHigher">Files at that rate or below it keep their own.</param>
public readonly record struct FixedRate(int SampleRate, bool OnlyFromHigher = false)
{
    /// <summary>The rate for a file.</summary>
    public int For(int fileRate) => OnlyFromHigher && fileRate <= SampleRate ? fileRate : SampleRate;
}

/// <summary>An output device of this computer.</summary>
/// <param name="Id">The system's own identifier; an empty one is that of no device.</param>
/// <param name="Name">What the system shows the user. Two devices can have the same.</param>
public sealed record AudioDevice(string Id, string Name)
{
    /// <summary>Whether a device of this system can be opened exclusively.</summary>
    public static bool SupportsExclusive => OperatingSystem.IsWindows() || OperatingSystem.IsLinux();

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
    public static AudioDeviceList List()
    {
        var shared = List(isExclusive: false);
        var list = new AudioDeviceList([.. shared.Select(each => each.Device)], shared.FirstOrDefault(each => each.IsDefault).Device);
        if (!OperatingSystem.IsLinux()) return list;
        return list with
        {
            ForExclusive = [.. List(isExclusive: true).Select(each => new ExclusiveDevice(each.Device, [.. shared.Where(other => other.CardId == each.Device.Id).Select(other => other.Device)]))],
        };
    }

    private static IReadOnlyList<NativeAudioOutput.ListedDevice> List(bool isExclusive) => NativeAudioOutput.ListDevices(
        (devices, capacity) => { unsafe { return NativeMethods.ka_list_devices(NativeMethods.BackendDevice, isExclusive ? 1 : 0, (NativeMethods.Device*)devices, capacity); } }) ?? [];
}

/// <summary>A device as it is listed for exclusive mode.</summary>
/// <param name="Shared">The same one as it is listed for shared mode: more than once if it has several outputs there; empty when it isn't there, or nobody says which it is.</param>
public sealed record ExclusiveDevice(AudioDevice Device, IReadOnlyList<AudioDevice> Shared);

/// <summary>The output devices the system has, as they are listed for shared mode.</summary>
/// <param name="Default">The one of them that is the system's default one; null when there is none or the system doesn't say.</param>
public sealed record AudioDeviceList(IReadOnlyList<AudioDevice> Devices, AudioDevice? Default)
{
    public static AudioDeviceList Empty { get; } = new([], null);

    /// <summary>
    /// Those for exclusive mode. They are the same, except on Linux: there they are the outputs of the sound cards, while shared mode
    /// has those of the sound server.
    /// </summary>
    public IReadOnlyList<ExclusiveDevice> ForExclusive { get; init; } = [.. Devices.Select(device => new ExclusiveDevice(device, [device]))];

    /// <summary>The devices to choose from in this mode.</summary>
    public IReadOnlyList<AudioDevice> In(bool isExclusive) => isExclusive ? [.. ForExclusive.Select(each => each.Device)] : Devices;

    /// <summary>
    /// What to play on instead of <paramref name="chosen"/>, a device of either mode or null for the default one, in this mode: the
    /// same device, if it has another identifier there. Exclusive mode needs a device: for the default one, or one that it hasn't, that is what
    /// the system uses now, or else the first. Null in exclusive mode when it has none at all. A device that isn't here now stays chosen.
    /// </summary>
    public AudioDevice? Counterpart(AudioDevice? chosen, bool isExclusive)
    {
        if (chosen?.FindIn(In(isExclusive)) is not null) return chosen;
        if (!isExclusive)
        {
            if (chosen?.FindIn(In(isExclusive: true)) is not { } card) return chosen;
            var outputs = ForExclusive.First(each => each.Device == card).Shared;
            return Default is not null && outputs.Contains(Default) ? Default : outputs.FirstOrDefault();
        }

        var shared = chosen?.FindIn(Devices);
        if (chosen is not null && shared is null) return chosen;
        return ((shared is null ? null : ForExclusive.FirstOrDefault(each => each.Shared.Contains(shared)))
            ?? (Default is null ? null : ForExclusive.FirstOrDefault(each => each.Shared.Contains(Default)))
            ?? ForExclusive.FirstOrDefault())?.Device;
    }
}

/// <summary>What came of <see cref="IAudioOutput.ResizeDeck"/>.</summary>
public enum DeckResize
{
    Done,

    /// <summary>The deck holds more than that: it takes nothing more from here on but a flush, and keeps its memory until it is asked again later.</summary>
    HoldsMore,

    /// <summary>There is not enough memory; the deck stays as it was.</summary>
    Failed,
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

    /// <summary>It is there for exclusive mode, but shared mode has no device that is known to be the same.</summary>
    NotShared,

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
