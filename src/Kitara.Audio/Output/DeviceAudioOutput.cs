namespace Kitara.Audio;

/// <summary>
/// A playback device of the system, or its default one, through miniaudio. In shared mode it opens the device as it is,
/// at its own rate (Kitara resamples to it). Exclusively, which only Windows offers, the device runs at the rate asked for as long
/// as it is open. It never changes how the system has set a device up, nor the system's default device.
/// </summary>
public sealed class DeviceAudioOutput() : NativeAudioOutput(NativeMethods.BackendDevice)
{
    /// <summary>Whether the user can have a device of this system exclusively.</summary>
    public static bool OffersExclusive => OperatingSystem.IsWindows();

    public override bool SupportsExclusive => OffersExclusive;
}
