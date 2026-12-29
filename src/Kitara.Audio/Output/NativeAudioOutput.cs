using System.Diagnostics;
using System.Text;

namespace Kitara.Audio;

/// <summary>
/// An <see cref="IAudioOutput"/> backed by the native wrapper. The native side owns the decks and
/// its consumer; nothing on the audio thread calls back into managed code. Notifications arrive on
/// a managed thread that blocks in the wrapper until one is pending.
/// </summary>
public abstract class NativeAudioOutput : IAudioOutput
{
    private readonly Thread? _notifications;
    private nint _handle;
    private int _disposed;

    private protected NativeAudioOutput(int backend)
    {
        if (NativeMethods.ka_output_create(backend, out _handle) != NativeMethods.Ok)
        {
            _handle = 0; // no backend at all: Open reports NoOutputDevice
            return;
        }
        _notifications = new Thread(DeliverNotifications) { IsBackground = true, Name = "kitara-audio-events" };
        _notifications.Start();
    }

    public AudioFormat Format { get; private set; }

    public event EventHandler<AudioOutputErrorEventArgs>? DeviceLost;

    public event EventHandler<AudioOutputErrorEventArgs>? Error;

    private protected nint Handle => Volatile.Read(ref _disposed) == 0 ? _handle : 0;

    public AudioOutputResult Open(AudioFormat format)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(format.Channels);
        ArgumentOutOfRangeException.ThrowIfNegative(format.SampleRate);
        Format = default;
        if (Handle == 0) return new AudioOutputResult(AudioOutputError.NoOutputDevice);
        var result = NativeMethods.ka_output_open(Handle, (uint)format.Channels, (uint)format.SampleRate, out var rate);
        if (result != NativeMethods.Ok) return new AudioOutputResult(ToError(result));
        Format = new AudioFormat((int)rate, format.Channels);
        return new AudioOutputResult(AudioOutputError.None, Format);
    }

    public AudioOutputResult Start() => Result(Handle == 0 ? NativeMethods.ErrorNotOpen : NativeMethods.ka_output_start(Handle));

    public AudioOutputResult Stop() => Result(Handle == 0 ? NativeMethods.ErrorNotOpen : NativeMethods.ka_output_stop(Handle));

    public void Close()
    {
        Format = default;
        if (Handle != 0) NativeMethods.ka_output_close(Handle);
    }

    public unsafe int Write(ReadOnlySpan<float> interleavedFrames, int deck)
    {
        var channels = Format.Channels;
        if (Handle == 0 || channels == 0) return 0;
        var count = WholeFrames(interleavedFrames, channels);
        fixed (float* frames = interleavedFrames) return (int)NativeMethods.ka_output_write(Handle, deck, frames, count);
    }

    public unsafe int Flush(ReadOnlySpan<float> replacement, int deck)
    {
        var channels = Format.Channels;
        if (Handle == 0 || channels == 0) return 0;
        var count = WholeFrames(replacement, channels);
        fixed (float* frames = replacement) return (int)NativeMethods.ka_output_flush(Handle, deck, frames, count);
    }

    private static uint WholeFrames(ReadOnlySpan<float> interleavedFrames, int channels) =>
        interleavedFrames.Length % channels == 0
            ? (uint)(interleavedFrames.Length / channels)
            : throw new ArgumentException($"The span must hold whole frames of {channels} samples.", nameof(interleavedFrames));

    public void SetVolume(double gain)
    {
        if (Handle != 0) NativeMethods.ka_output_set_volume(Handle, (float)gain);
    }

    public unsafe void SetEqualiser(EqualiserCurve? curve, int deck)
    {
        if (Handle == 0) return;
        var gains = curve is null ? [] : curve.GainSpan;
        int result;
        fixed (double* first = gains) result = NativeMethods.ka_output_set_equaliser(Handle, deck, curve?.PreAmp ?? 0, first, (uint)gains.Length);
        Debug.Assert(result == NativeMethods.Ok, "A curve is checked when it is made.");
    }

    public void FadeOut(TimeSpan length)
    {
        if (Handle != 0) NativeMethods.ka_output_fade_out(Handle, (uint)length.TotalMilliseconds);
    }

    public void FadeIn(TimeSpan length)
    {
        if (Handle != 0) NativeMethods.ka_output_fade_in(Handle, (uint)length.TotalMilliseconds);
    }

    public bool IsFadedOut => Handle != 0 && NativeMethods.ka_output_is_faded_out(Handle) != 0;

    public long FramesConsumed => Handle == 0 ? 0 : (long)NativeMethods.ka_output_frames_consumed(Handle);

    public long ReadPosition(int deck) => Handle == 0 ? 0 : (long)NativeMethods.ka_output_read_position(Handle, deck);

    public void MarkEndOfStream(int deck, bool isComplete = true)
    {
        if (Handle != 0) NativeMethods.ka_output_end_of_stream(Handle, deck, isComplete ? 1 : 0);
    }

    public int PlayingDeck => Handle == 0 ? 0 : NativeMethods.ka_output_playing_deck(Handle);

    public int SetJoin(bool joins) => Handle == 0 ? 0 : NativeMethods.ka_output_set_join(Handle, joins ? 1 : 0);

    public int SetOverlappingJoin(long start, int frames, int fadeInFrames) =>
        Handle == 0 ? 0 : NativeMethods.ka_output_set_overlapping_join(Handle, (ulong)start, (uint)frames, (uint)fadeInFrames);

    public bool IsOverlapping => Handle != 0 && NativeMethods.ka_output_is_overlapping(Handle) != 0;

    public void EndOverlap()
    {
        if (Handle != 0) NativeMethods.ka_output_end_overlap(Handle);
    }

    public void PlayDeck(int deck)
    {
        if (Handle != 0) NativeMethods.ka_output_play_deck(Handle, deck);
    }

    public long UnderrunFrames => Handle == 0 ? 0 : (long)NativeMethods.ka_output_underrun_frames(Handle);

    /// <summary>
    /// Stops and frees the output. Safe to call from a <see cref="DeviceLost"/> or <see cref="Error"/>
    /// handler. The native object is freed by the notification thread once it has left the wrapper.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        GC.SuppressFinalize(this);
        Format = default;
        if (_notifications is null) return;
        NativeMethods.ka_output_wake(_handle);
        if (Thread.CurrentThread != _notifications) _notifications.Join();
    }

    private void DeliverNotifications()
    {
        while (true)
        {
            var events = NativeMethods.ka_output_wait_events(_handle);
            if ((events & NativeMethods.EventWake) != 0 || Volatile.Read(ref _disposed) != 0) break;
            if ((events & NativeMethods.EventDeviceLost) != 0)
                DeviceLost?.Invoke(this, new AudioOutputErrorEventArgs(AudioOutputError.DeviceLost, ErrorMessage()));
            if ((events & NativeMethods.EventError) != 0)
                Error?.Invoke(this, new AudioOutputErrorEventArgs(AudioOutputError.DeviceFailed, ErrorMessage()));
        }
        // Dispose has been called (possibly from a handler above); nobody else is inside the wrapper now.
        while (Volatile.Read(ref _disposed) == 0) NativeMethods.ka_output_wait_events(_handle);
        NativeMethods.ka_output_destroy(_handle);
        _handle = 0;
    }

    private unsafe string ErrorMessage()
    {
        var buffer = stackalloc byte[512];
        var length = NativeMethods.ka_output_error_message(_handle, buffer, 512);
        return Encoding.UTF8.GetString(buffer, length);
    }

    private static AudioOutputResult Result(int nativeResult) => new(ToError(nativeResult));

    private static AudioOutputError ToError(int nativeResult) => nativeResult switch
    {
        NativeMethods.Ok => AudioOutputError.None,
        NativeMethods.ErrorNoDevice => AudioOutputError.NoOutputDevice,
        NativeMethods.ErrorFormatUnsupported => AudioOutputError.FormatUnsupported,
        NativeMethods.ErrorNotOpen => AudioOutputError.NotOpen,
        _ => AudioOutputError.DeviceFailed,
    };
}
