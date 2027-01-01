using System.Runtime.InteropServices;

namespace Kitara.Audio;

/// <summary>Source-generated bindings to the native wrapper (native/include/kitara_audio.h).</summary>
internal static unsafe partial class NativeMethods
{
    private const string Library = "kitara_audio";

    internal const int BackendDevice = 0;
    internal const int BackendCapture = 1;
    internal const int BackendNull = 2;

    internal const int Ok = 0;
    internal const int ErrorInvalidArgument = -1;
    internal const int ErrorOutOfMemory = -2;
    internal const int ErrorNoDevice = -3;
    internal const int ErrorDeviceFailed = -4;
    internal const int ErrorFormatUnsupported = -5;
    internal const int ErrorNotOpen = -6;
    internal const int ErrorDeviceInUse = -7;
    internal const int ErrorExclusiveRefused = -8;
    internal const int ErrorNotShared = -9;

    internal const uint EventDeviceLost = 1;
    internal const uint EventError = 2;
    internal const uint EventWake = 4;
    internal const uint EventDefaultChanged = 8;

    internal const int DeviceTextSize = 256;

    /// <summary>ka_device: UTF-8 texts that end at their first zero, and whether it is the default one.</summary>
    internal struct Device
    {
        internal fixed byte Id[DeviceTextSize];
        internal fixed byte Name[DeviceTextSize];
        internal fixed byte CardId[DeviceTextSize];
        internal int IsDefault;
    }

    [LibraryImport(Library)]
    internal static partial int ka_list_devices(int backend, int exclusive, Device* devices, int capacity);

    [LibraryImport(Library)]
    internal static partial int ka_output_list_devices(nint output, Device* devices, int capacity);

    [LibraryImport(Library)]
    internal static partial int ka_output_create(int backend, out nint output);

    [LibraryImport(Library)]
    internal static partial void ka_output_destroy(nint output);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int ka_output_open(nint output, uint channels, uint sampleRate, string? deviceId, int exclusive, out uint actualSampleRate);

    [LibraryImport(Library)]
    internal static partial void ka_output_silence(nint output);

    [LibraryImport(Library)]
    internal static partial int ka_output_is_silenced(nint output);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int ka_output_reopen(nint output, uint sampleRate, string? deviceId, int exclusive, out uint actualSampleRate);

    [LibraryImport(Library)]
    internal static partial int ka_output_has_default_moved(nint output);

    [LibraryImport(Library)]
    internal static partial int ka_output_has_failed(nint output);

    [LibraryImport(Library)]
    internal static partial long ka_output_ticks(nint output);

    [LibraryImport(Library)]
    internal static partial int ka_output_start(nint output);

    [LibraryImport(Library)]
    internal static partial int ka_output_stop(nint output);

    [LibraryImport(Library)]
    internal static partial void ka_output_close(nint output);

    [LibraryImport(Library)]
    internal static partial uint ka_output_write(nint output, int deck, float* frames, uint frameCount);

    [LibraryImport(Library)]
    internal static partial uint ka_output_flush(nint output, int deck, float* frames, uint frameCount);

    [LibraryImport(Library)]
    internal static partial int ka_output_resize_deck(nint output, int deck, uint milliseconds);

    [LibraryImport(Library)]
    internal static partial void ka_output_set_volume(nint output, float gain);

    [LibraryImport(Library)]
    internal static partial int ka_output_set_equaliser(nint output, int deck, double preAmp, double* gains, uint bands);

    [LibraryImport(Library)]
    internal static partial void ka_output_fade_out(nint output, uint milliseconds);

    [LibraryImport(Library)]
    internal static partial void ka_output_fade_in(nint output, uint milliseconds);

    [LibraryImport(Library)]
    internal static partial int ka_output_is_faded_out(nint output);

    [LibraryImport(Library)]
    internal static partial ulong ka_output_frames_consumed(nint output);

    [LibraryImport(Library)]
    internal static partial ulong ka_output_read_position(nint output, int deck);

    [LibraryImport(Library)]
    internal static partial void ka_output_end_of_stream(nint output, int deck, int complete);

    [LibraryImport(Library)]
    internal static partial int ka_output_set_join(nint output, int joins);

    [LibraryImport(Library)]
    internal static partial int ka_output_set_overlapping_join(nint output, ulong start, uint frameCount, uint fadeInFrames);

    [LibraryImport(Library)]
    internal static partial int ka_output_is_overlapping(nint output);

    [LibraryImport(Library)]
    internal static partial void ka_output_end_overlap(nint output);

    [LibraryImport(Library)]
    internal static partial void ka_output_play_deck(nint output, int deck);

    [LibraryImport(Library)]
    internal static partial int ka_output_playing_deck(nint output);

    [LibraryImport(Library)]
    internal static partial ulong ka_output_underrun_frames(nint output);

    [LibraryImport(Library)]
    internal static partial uint ka_output_capture_drain(nint output, float* destination, uint frameCount);

    [LibraryImport(Library)]
    internal static partial uint ka_output_capture_drain_s32(nint output, int* destination, uint frameCount);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int ka_output_capture_raise(nint output, uint events, string? message);

    [LibraryImport(Library)]
    internal static partial uint ka_output_wait_events(nint output);

    [LibraryImport(Library)]
    internal static partial void ka_output_wake(nint output);

    [LibraryImport(Library)]
    internal static partial int ka_output_error_message(nint output, byte* buffer, int bufferSize);
}
