using System.Diagnostics;
using System.Runtime.InteropServices;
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
    private bool _isDisposedByHandler;
    private int _channels; // of the sound that Reopen can go on with; 0 for none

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

    public event EventHandler? DefaultDeviceChanged;

    private protected nint Handle => Volatile.Read(ref _disposed) == 0 ? _handle : 0;

    /// <summary>As <c>ka_list_devices</c>: fills an array of so many devices and returns how many there are, or an error.</summary>
    internal delegate int DeviceList(nint devices, int capacity);

    /// <summary>A device as listed, with the identifier of the same one in exclusive mode, if that is another; else empty.</summary>
    internal readonly record struct ListedDevice(AudioDevice Device, string CardId, bool IsDefault);

    internal static unsafe IReadOnlyList<ListedDevice>? ListDevices(DeviceList list)
    {
        var devices = new NativeMethods.Device[32];
        int count;
        while (true)
        {
            fixed (NativeMethods.Device* first = devices) count = list((nint)first, devices.Length);
            if (count <= devices.Length) break;
            devices = new NativeMethods.Device[count];
        }

        if (count < 0) return null;
        var found = new List<ListedDevice>();
        for (var i = 0; i < count; i++)
        {
            fixed (byte* id = devices[i].Id, name = devices[i].Name, cardId = devices[i].CardId)
                found.Add(new ListedDevice(new AudioDevice(Text(id), Text(name)), Text(cardId), devices[i].IsDefault != 0));
        }

        return found;

        static string Text(byte* text) => Encoding.UTF8.GetString(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(text));
    }

    public virtual IReadOnlyList<AudioDevice>? ListDevices()
    {
        var handle = Handle;
        return handle == 0 ? [] : ListDevices((devices, capacity) => { unsafe { return NativeMethods.ka_output_list_devices(handle, (NativeMethods.Device*)devices, capacity); } })?.Select(each => each.Device).ToList();
    }

    public bool SupportsExclusive { get; private protected set; } = true;

    /// <summary>What a backend that has no devices of its own puts in for them.</summary>
    /// <param name="sampleRate">What was asked for; changes to what the device then runs at.</param>
    private protected virtual AudioOutputError FindDevice(AudioDevice? device, bool isExclusive, ref int sampleRate) => AudioOutputError.None;

    public AudioOutputResult Open(AudioFormat format, AudioDevice? device = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(format.Channels);
        ArgumentOutOfRangeException.ThrowIfNegative(format.SampleRate);
        return Open(format, device, isAgain: false);
    }

    public AudioOutputResult Reopen(AudioDevice? device = null, int sampleRate = 0, bool isExclusive = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sampleRate);
        return _channels == 0
            ? new AudioOutputResult(AudioOutputError.NotOpen)
            : Open(new AudioFormat(sampleRate, _channels, isExclusive), device, isAgain: true);
    }

    private AudioOutputResult Open(AudioFormat format, AudioDevice? device, bool isAgain)
    {
        var opened = OpenNative(format, device, isAgain);
        Format = opened.Format;
        _channels = opened.Succeeded || (isAgain && opened.Error is (AudioOutputError.DeviceInUse or AudioOutputError.ExclusiveRefused or AudioOutputError.NotShared)) ? format.Channels : 0;
        return opened;
    }

    private AudioOutputResult OpenNative(AudioFormat format, AudioDevice? device, bool isAgain)
    {
        Format = default;
        if (Handle == 0) return new AudioOutputResult(AudioOutputError.NoOutputDevice);
        var sampleRate = format.SampleRate;
        if (FindDevice(device, format.IsExclusive, ref sampleRate) is var error and not AudioOutputError.None)
        {
            NativeMethods.ka_output_close(Handle);
            return new AudioOutputResult(error);
        }

        var exclusive = format.IsExclusive ? 1 : 0;
        var result = isAgain
            ? NativeMethods.ka_output_reopen(Handle, (uint)sampleRate, device?.Id, exclusive, out var rate)
            : NativeMethods.ka_output_open(Handle, (uint)format.Channels, (uint)sampleRate, device?.Id, exclusive, out rate);
        if (result != NativeMethods.Ok) return new AudioOutputResult(ToError(result));
        return new AudioOutputResult(AudioOutputError.None, format with { SampleRate = (int)rate });
    }

    public void Silence()
    {
        if (Handle != 0) NativeMethods.ka_output_silence(Handle);
    }

    public bool IsSilenced => Handle != 0 && NativeMethods.ka_output_is_silenced(Handle) != 0;

    public virtual bool HasDefaultMoved => Handle != 0 && NativeMethods.ka_output_has_default_moved(Handle) != 0;

    public bool HasFailed => Handle != 0 && NativeMethods.ka_output_has_failed(Handle) != 0;

    public virtual long Ticks => Handle == 0 ? -1 : NativeMethods.ka_output_ticks(Handle);

    public AudioOutputResult Start() => Result(Handle == 0 ? NativeMethods.ErrorNotOpen : NativeMethods.ka_output_start(Handle));

    public AudioOutputResult Stop() => Result(Handle == 0 ? NativeMethods.ErrorNotOpen : NativeMethods.ka_output_stop(Handle));

    public void Close()
    {
        Format = default;
        _channels = 0;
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

    public DeckResize ResizeDeck(TimeSpan length, int deck) => (Handle == 0 ? 1 : NativeMethods.ka_output_resize_deck(Handle, deck, (uint)length.TotalMilliseconds)) switch
    {
        1 => DeckResize.Done,
        0 => DeckResize.HoldsMore,
        _ => DeckResize.Failed,
    };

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
    /// handler: then the notification thread frees the native object, once it has left the wrapper. Else that is done here, after that
    /// thread has ended, as it can end before the call that wakes it has returned.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        GC.SuppressFinalize(this);
        Format = default;
        if (_notifications is null) return;
        _isDisposedByHandler = Thread.CurrentThread == _notifications;
        Wake();
        if (_isDisposedByHandler) return;
        _notifications.Join();
        Destroy();
    }

    private protected virtual void Wake() => NativeMethods.ka_output_wake(_handle);

    private protected virtual void Destroy()
    {
        NativeMethods.ka_output_destroy(_handle);
        _handle = 0;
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
            if ((events & NativeMethods.EventDefaultChanged) != 0)
                DefaultDeviceChanged?.Invoke(this, EventArgs.Empty);
        }

        if (_isDisposedByHandler) Destroy(); // by one of the handlers above; nobody else is inside the wrapper then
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
        NativeMethods.ErrorDeviceInUse => AudioOutputError.DeviceInUse,
        NativeMethods.ErrorExclusiveRefused => AudioOutputError.ExclusiveRefused,
        NativeMethods.ErrorNotShared => AudioOutputError.NotShared,
        _ => AudioOutputError.DeviceFailed,
    };
}
