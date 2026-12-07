namespace Kitara.Audio;

/// <summary>
/// The OS default playback device through miniaudio, shared mode only. It opens the device as it is,
/// at its own rate (Kitara resamples to it): it never changes a device's rate, exclusive state or
/// the system's default device.
/// </summary>
public sealed class DeviceAudioOutput() : NativeAudioOutput(NativeMethods.BackendDevice);
