namespace Kitara.Audio;

/// <summary>
/// A playback device of the system, or its default one, through miniaudio, shared mode only. It opens the device as it is,
/// at its own rate (Kitara resamples to it): it never changes a device's rate, exclusive state or
/// the system's default device.
/// </summary>
public sealed class DeviceAudioOutput() : NativeAudioOutput(NativeMethods.BackendDevice);
