namespace Kitara.Audio;

/// <summary>
/// An output with no device: the caller of <see cref="Drain"/> is the consumer and can take frames
/// as fast as it likes. For tests. Opened with a sample rate of 0 it runs at 48000.
/// </summary>
public sealed class CaptureAudioOutput() : NativeAudioOutput(NativeMethods.BackendCapture)
{
    /// <summary>Takes up to as many whole frames as fit in <paramref name="destination"/>.</summary>
    /// <returns>Frames taken; 0 while stopped, as a stopped device would.</returns>
    public unsafe int Drain(Span<float> destination)
    {
        var channels = Format.Channels;
        if (Handle == 0 || channels == 0) return 0;
        fixed (float* frames = destination)
            return (int)NativeMethods.ka_output_capture_drain(Handle, frames, (uint)(destination.Length / channels));
    }

    /// <summary>Behaves as if the device disappeared: stops consuming and raises <see cref="NativeAudioOutput.DeviceLost"/>.</summary>
    public void SimulateDeviceLost(string message) => Raise(NativeMethods.EventDeviceLost, message);

    /// <summary>Raises <see cref="NativeAudioOutput.Error"/> as a backend error would.</summary>
    public void SimulateError(string message) => Raise(NativeMethods.EventError, message);

    private void Raise(uint events, string message)
    {
        if (Handle != 0) NativeMethods.ka_output_capture_raise(Handle, events, message);
    }
}
