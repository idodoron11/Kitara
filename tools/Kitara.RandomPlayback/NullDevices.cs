using Kitara.Audio;

namespace Kitara.RandomPlayback;

/// <summary>
/// The null output, which takes sound in real time and makes none, as if it were several devices. What is asked of a device is answered here; the sound goes to the null output, which
/// runs at 48 kHz in shared mode and at any rate in exclusive mode. It also adds up what a listener would have missed, which the output itself forgets whenever it is opened.
/// </summary>
internal sealed class NullDevices : IAudioOutput, IDevices
{
    private const int PeriodsPerSecond = 100, MostFramesInBlock = 512; // of what the null output asks for: a longer period, as of 96 kHz, comes in more than one block

    private readonly NullAudioOutput _inner = new();
    private readonly Lock _lock = new();
    private readonly AudioDevice _null; // exclusive mode is only for a device that is named
    private IReadOnlyList<CaptureDevice> _present = [];
    private CaptureDevice? _default, _open;
    private bool _isOpenedAsDefault;
    private volatile bool _isLost;
    private long _lastUnderrun, _lastPlayed; // frames, since the output was opened
    private double _underrun, _played; // seconds, since the start
    private Task _told = Task.CompletedTask;
    private int _opening; // goes up as it begins to be opened or closed, and again when that is done: odd in between

    public NullDevices() => _null = _inner.ListDevices()![0];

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

    /// <summary>Done once Kitara has been told of what happened to the devices so far.</summary>
    public Task Told => _told;

    public void MakeDefault(CaptureDevice device)
    {
        lock (_lock) _default = device;
        _told = Task.Run(() => DefaultDeviceChanged?.Invoke(this, EventArgs.Empty)); // as the system does: on another thread, a moment later
    }

    public void Unplug(CaptureDevice device, CaptureDevice? nextDefault)
    {
        lock (_lock)
        {
            _present = [.. _present.Where(other => other != device)];
            if (_default == device) _default = nextDefault;
            if (_open != device) return;
            Count();
            _isLost = true;
        }

        _told = Task.Run(() => DeviceLost?.Invoke(this, new AudioOutputErrorEventArgs(AudioOutputError.DeviceLost, "It was unplugged.")));
    }

    /// <summary>How many seconds of silence were heard so far where sound should have been: not those of a pause, a stop, a skip or a device that was lost.</summary>
    public double Underrun
    {
        get
        {
            lock (_lock)
            {
                Count();
                return _underrun;
            }
        }
    }

    /// <summary>How many seconds of sound the devices took so far.</summary>
    public double Played
    {
        get
        {
            lock (_lock)
            {
                Count();
                return _played;
            }
        }
    }

    /// <summary>
    /// How many seconds of silence the device was given since it was opened, with no underrun: also those of a pause and a stop, and those between two files that should have followed
    /// each other at once. The output itself can't tell those apart. Only the difference between two of these says something, and only with the same <c>Opening</c>, which is null while
    /// it is being opened.
    /// </summary>
    public (int? Opening, double Seconds) Silent
    {
        get
        {
            var (opening, rate) = (Volatile.Read(ref _opening), _inner.Format.SampleRate);
            if (rate == 0) return (null, 0);
            var blocksPerSecond = PeriodsPerSecond * (((rate / PeriodsPerSecond) + MostFramesInBlock - 1) / MostFramesInBlock);
            var least = long.MaxValue;
            for (var i = 0; i < 5; i++) // a block counts as asked for a moment before its frames count
            {
                var frames = _inner.FramesConsumed + _inner.UnderrunFrames;
                least = Math.Min(least, (_inner.Ticks * (rate / blocksPerSecond)) - frames);
                Thread.SpinWait(2000);
            }

            return (Volatile.Read(ref _opening) == opening && opening % 2 == 0 ? opening : null, least / (double)rate);
        }
    }

    private void Count()
    {
        var frames = _inner.UnderrunFrames;
        var rate = _inner.Format.SampleRate;
        if (rate > 0 && !_isLost) _underrun += Math.Max(0, frames - _lastUnderrun) / (double)rate;
        _lastUnderrun = frames;
        var played = _inner.FramesConsumed;
        if (rate > 0) _played += (played < _lastPlayed ? played : played - _lastPlayed) / (double)rate;
        _lastPlayed = played;
    }

    // ------------------------------------------------------------------ the devices

    public IReadOnlyList<AudioDevice>? ListDevices()
    {
        lock (_lock) return [.. _present.Select(each => each.Device)];
    }

    public bool SupportsExclusive => true;

    public AudioFormat Format => _open is null ? default : _inner.Format;

    public bool HasFailed => _isLost || _inner.HasFailed;

    public bool IsSilenced => _isLost || _inner.IsSilenced;

    public bool HasDefaultMoved
    {
        get
        {
            lock (_lock) return _open is not null && _isOpenedAsDefault && _open != _default;
        }
    }

    public AudioOutputResult Open(AudioFormat format, AudioDevice? device = null) => OpenOn(device, format, to => _inner.Open(format, to));

    public AudioOutputResult Reopen(AudioDevice? device = null, int sampleRate = 0, bool isExclusive = false) =>
        OpenOn(device, new AudioFormat(sampleRate, 2, isExclusive), to => _inner.Reopen(to, sampleRate, isExclusive));

    private AudioOutputResult OpenOn(AudioDevice? device, AudioFormat format, Func<AudioDevice?, AudioOutputResult> open)
    {
        lock (_lock)
        {
            Count();
            using var opening = new Opening(this);
            _open = null;
            var found = device is null ? _default : _present.FirstOrDefault(each => each.Device.Id == device.Id);
            var error = found is null ? AudioOutputError.NoOutputDevice
                : format.IsExclusive && found.IsInUse ? AudioOutputError.DeviceInUse
                : format.IsExclusive && found.RefusesExclusive ? AudioOutputError.ExclusiveRefused
                : AudioOutputError.None;
            if (error == AudioOutputError.NoOutputDevice) _inner.Close();
            if (error != AudioOutputError.None) return new AudioOutputResult(error);
            var opened = open(format.IsExclusive ? _null : null);
            (_lastUnderrun, _lastPlayed) = (_inner.UnderrunFrames, 0);
            if (!opened.Succeeded) return opened;
            (_open, _isOpenedAsDefault, _isLost) = (found, device is null, false);
            return opened;
        }
    }

    public void Close()
    {
        lock (_lock)
        {
            Count();
            using var opening = new Opening(this);
            _open = null;
            _isLost = false;
            _inner.Close();
            _lastPlayed = 0;
        }
    }

    /// <summary>While the output is being opened or closed what it counts is neither of the one before nor of the next.</summary>
    private readonly ref struct Opening
    {
        private readonly NullDevices _devices;

        public Opening(NullDevices devices) => Interlocked.Increment(ref (_devices = devices)._opening);

        public void Dispose() => Interlocked.Increment(ref _devices._opening);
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
