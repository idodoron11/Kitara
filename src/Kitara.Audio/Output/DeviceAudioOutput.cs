namespace Kitara.Audio;

/// <summary>
/// A playback device of the system, or its default one, through miniaudio. In shared mode it opens the device as it is,
/// at its own rate (Kitara resamples to it). Exclusively, which only Windows and Linux offer, the device runs at the rate asked for as long
/// as it is open. It never changes how the system has set a device up, nor the system's default device.
/// </summary>
public sealed class DeviceAudioOutput : NativeAudioOutput
{
    public DeviceAudioOutput() : base(NativeMethods.BackendDevice) => SupportsExclusive = AudioDevice.SupportsExclusive;
}
