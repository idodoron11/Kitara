using Kitara.Audio;

namespace Kitara.RandomPlayback;

/// <summary>What the devices of the pretended computer are, and how the user of it plugs them. None is a real one.</summary>
internal interface IDevices
{
    /// <summary>What Kitara plays through.</summary>
    IAudioOutput Output { get; }

    IReadOnlyList<CaptureDevice> Present { set; }

    /// <summary>The user makes another device the system's default one.</summary>
    void MakeDefault(CaptureDevice device);

    /// <summary>The user unplugs a device. If it is the default one, <paramref name="nextDefault"/> is that from then on.</summary>
    void Unplug(CaptureDevice device, CaptureDevice? nextDefault);
}

internal static class PretendedDevices
{
    /// <summary>The default device is one of these two.</summary>
    public static CaptureDevice Speakers { get; } = new(new AudioDevice("speakers", "Speakers"), 48000);

    public static CaptureDevice Monitor { get; } = new(new AudioDevice("monitor", "Monitor"), 44100);

    public static CaptureDevice Headphones { get; } = new(new AudioDevice("headphones", "Headphones"), 48000);

    public static CaptureDevice Card { get; } = new(new AudioDevice("card", "Card"), 44100);

    public static CaptureDevice InUse { get; } = new(new AudioDevice("inUse", "Device in use"), 48000) { IsInUse = true };

    public static CaptureDevice Refusing { get; } = new(new AudioDevice("refusing", "Refusing device"), 44100) { RefusesExclusive = true };

    /// <summary>Those that are chosen by the commands.</summary>
    public static IReadOnlyList<CaptureDevice> ToChoose { get; } = [Headphones, Card, InUse, Refusing];
}
