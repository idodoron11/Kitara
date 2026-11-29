// PROTOTYPE (audio engine spike) - throwaway, never merged.
// macOS-only guard rails around hog mode / nominal rate; see the SAFETY RULES comment in native/kitara_audio.c.
using System.Runtime.InteropServices;

namespace Spike;

public static unsafe partial class Native
{
    [LibraryImport(Lib)] public static partial int ka_mac_device_safe(nint e, int index, byte* why, int len);
    [LibraryImport(Lib)] public static partial int ka_mac_rate_supported(nint e, int index, double rate);
    [LibraryImport(Lib)] public static partial double ka_mac_get_rate(nint e, int index);
    [LibraryImport(Lib)] public static partial void ka_mac_restore(nint e);
    [LibraryImport(Lib)] public static partial void ka_mac_recover(nint e);

    /// <summary>True if the device may be hogged / re-rated; <paramref name="transport"/> names why not.</summary>
    public static bool MacDeviceSafe(nint e, int index, out string transport)
    {
        byte* buf = stackalloc byte[64];
        int ok = ka_mac_device_safe(e, index, buf, 64);
        transport = System.Runtime.InteropServices.Marshal.PtrToStringUTF8((nint)buf) ?? "?";
        return ok == 1;
    }
}
