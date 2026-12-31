using Kitara.Audio;

namespace Kitara.RandomPlayback;

/// <summary>
/// The null output, which takes sound in real time and makes none, as if it were several devices. What is asked of a device is answered here; the sound goes to the null output at the
/// rate that the device would run at. It also adds up what a listener would have missed, which the output itself forgets whenever it is opened.
/// </summary>
internal sealed class NullDevices : IAudioOutput, IDevices
{
    private readonly NullAudioOutput _inner = new();
    private readonly Lock _lock = new();
    private IReadOnlyList<CaptureDevice> _present = [];
    private CaptureDevice? _default, _open;
    private bool _isOpenedAsDefault, _isExclusive;
    private volatile bool _isLost;
    private long _lastUnderrun; // frames, since the output was opened
    private double _underrun; // seconds, since the start

    public IAudioOutput Output => this;

    public IReadOnlyList<CaptureDevice> Present
    {
        set
        {
            lock (_lock)
            {
                _present = value;
                _default ??= value[0];
            }
        }
    }

    public void MakeDefault(CaptureDevice device)
    {
        lock (_lock) _default = device;
        _ = Task.Run(() => DefaultDeviceChanged?.Invoke(this, EventArgs.Empty)); // as the system does: on another thread, a moment later
    }

    public void Unplug(CaptureDevice device, CaptureDevice? nextDefault)
    {
        lock (_lock)
        {
            _present = [.. _present.Where(other => other != device)];
            if (_default == device) _default = nextDefault;
            if (_open != device) return;
            CountUnderrun();
            _isLost = true;
        }

        _ = Task.Run(() => DeviceLost?.Invoke(this, new AudioOutputErrorEventArgs(AudioOutputError.DeviceLost, "It was unplugged.")));
    }

    /// <summary>How many seconds of silence were heard so far where sound should have been: not those of a pause, a stop, a skip or a device that was lost.</summary>
    public double Underrun
    {
        get
        {
            lock (_lock)
            {
                CountUnderrun();
                return _underrun;
            }
        }
    }

    private void CountUnderrun()
    {
        var frames = _inner.UnderrunFrames;
        var rate = _inner.Format.SampleRate;
        if (rate > 0 && !_isLost) _underrun += Math.Max(0, frames - _lastUnderrun) / (double)rate;
        _lastUnderrun = frames;
    }

    // ------------------------------------------------------------------ the devices

    public IReadOnlyList<AudioDevice>? ListDevices()
    {
        lock (_lock) return [.. _present.Select(each => each.Device)];
    }

    public bool SupportsExclusive => true;

    public AudioFormat Format => _open is null ? default : _inner.Format with { IsExclusive = _isExclusive };

    public bool HasFailed => _isLost || _inner.HasFailed;

    public bool IsSilenced => _isLost || _inner.IsSilenced;

    public bool HasDefaultMoved
    {
        get
        {
            lock (_lock) return _open is not null && _isOpenedAsDefault && _open != _default;
        }
    }

    public AudioOutputResult Open(AudioFormat format, AudioDevice? device = null) => OpenOn(device, format, rate => _inner.Open(new AudioFormat(rate, format.Channels)));

    public AudioOutputResult Reopen(AudioDevice? device = null, int sampleRate = 0, bool isExclusive = false) =>
        OpenOn(device, new AudioFormat(sampleRate, 2, isExclusive), rate => _inner.Reopen(sampleRate: rate));

    private AudioOutputResult OpenOn(AudioDevice? device, AudioFormat format, Func<int, AudioOutputResult> open)
    {
        lock (_lock)
        {
            CountUnderrun();
            _open = null;
            var found = device is null ? _default : _present.FirstOrDefault(each => each.Device.Id == device.Id);
            var error = found is null ? AudioOutputError.NoOutputDevice
                : format.IsExclusive && found.IsInUse ? AudioOutputError.DeviceInUse
                : format.IsExclusive && found.RefusesExclusive ? AudioOutputError.ExclusiveRefused
                : AudioOutputError.None;
            if (error == AudioOutputError.NoOutputDevice) _inner.Close();
            if (error != AudioOutputError.None) return new AudioOutputResult(error);
            var opened = open(format.IsExclusive && format.SampleRate != 0 ? format.SampleRate : found!.SampleRate);
            _lastUnderrun = _inner.UnderrunFrames;
            if (!opened.Succeeded) return opened;
            (_open, _isOpenedAsDefault, _isExclusive, _isLost) = (found, device is null, format.IsExclusive, false);
            return opened with { Format = Format };
        }
    }

    public void Close()
    {
        lock (_lock)
        {
            CountUnderrun();
            _open = null;
            _isLost = false;
        }

        _inner.Close();
    }

    public event EventHandler<AudioOutputErrorEventArgs>? DeviceLost;

    public event EventHandler? DefaultDeviceChanged;

    public event EventHandler<AudioOutputErrorEventArgs>? Error { add => _inner.Error += value; remove => _inner.Error -= value; }

    // ------------------------------------------------------------------ the sound, which is the null output's

    public void Silence() => _inner.Silence();

    public long Ticks => _inner.Ticks;

    public AudioOutputResult Start() => _inner.Start();

    public AudioOutputResult Stop() => _inner.Stop();

    public int Write(ReadOnlySpan<float> interleavedFrames, int deck) => _inner.Write(interleavedFrames, deck);

    public int Flush(ReadOnlySpan<float> replacement, int deck) => _inner.Flush(replacement, deck);

    public DeckResize ResizeDeck(TimeSpan length, int deck) => _inner.ResizeDeck(length, deck);

    public void SetVolume(double gain) => _inner.SetVolume(gain);

    public void SetEqualiser(EqualiserCurve? curve, int deck) => _inner.SetEqualiser(curve, deck);

    public void FadeOut(TimeSpan length) => _inner.FadeOut(length);

    public void FadeIn(TimeSpan length) => _inner.FadeIn(length);

    public bool IsFadedOut => _inner.IsFadedOut;

    public long FramesConsumed => _inner.FramesConsumed;

    public long ReadPosition(int deck) => _inner.ReadPosition(deck);

    public void MarkEndOfStream(int deck, bool isComplete = true) => _inner.MarkEndOfStream(deck, isComplete);

    public int SetJoin(bool joins) => _inner.SetJoin(joins);

    public int SetOverlappingJoin(long start, int frames, int fadeInFrames) => _inner.SetOverlappingJoin(start, frames, fadeInFrames);

    public bool IsOverlapping => _inner.IsOverlapping;

    public void EndOverlap() => _inner.EndOverlap();

    public void PlayDeck(int deck) => _inner.PlayDeck(deck);

    public int PlayingDeck => _inner.PlayingDeck;

    public long UnderrunFrames => _inner.UnderrunFrames;

    public void Dispose() => _inner.Dispose();
}
