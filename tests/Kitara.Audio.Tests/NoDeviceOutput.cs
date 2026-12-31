namespace Kitara.Audio.Tests;

/// <summary>A hand-written output for a machine with no output device: every open fails.</summary>
public sealed class NoDeviceOutput : IAudioOutput
{
    public IReadOnlyList<AudioDevice> ListDevices() => [];

    public AudioOutputResult Open(AudioFormat format, AudioDevice? device) => new(AudioOutputError.NoOutputDevice, default);

    public void Silence() { }

    public bool IsSilenced => false;

    public bool SupportsExclusive => true;

    public AudioOutputResult Reopen(AudioDevice? device, int sampleRate, bool isExclusive) => new(AudioOutputError.NotOpen, default);

    public bool HasDefaultMoved => false;

    public bool HasFailed => false;

    public long Ticks => -1;

    public AudioFormat Format => default;

    public AudioOutputResult Start() => new(AudioOutputError.NotOpen, default);

    public AudioOutputResult Stop() => new(AudioOutputError.NotOpen, default);

    public void Close() { }

    public int Write(ReadOnlySpan<float> interleavedFrames, int deck) => 0;

    public int Flush(ReadOnlySpan<float> replacement, int deck) => 0;

    public DeckResize ResizeDeck(TimeSpan length, int deck) => DeckResize.Done;

    public void SetVolume(double gain) { }

    public void SetEqualiser(EqualiserCurve? curve, int deck) { }

    public void FadeOut(TimeSpan length) { }

    public void FadeIn(TimeSpan length) { }

    public bool IsFadedOut => false;

    public long FramesConsumed => 0;

    public long ReadPosition(int deck) => 0;

    public void MarkEndOfStream(int deck, bool isComplete = true) { }

    public int SetJoin(bool joins) => 0;

    public int SetOverlappingJoin(long start, int frames, int fadeInFrames) => 0;

    public bool IsOverlapping => false;

    public void EndOverlap() { }

    public void PlayDeck(int deck) { }

    public int PlayingDeck => 0;

    public long UnderrunFrames => 0;

    public event EventHandler<AudioOutputErrorEventArgs>? DeviceLost { add { } remove { } }

    public event EventHandler<AudioOutputErrorEventArgs>? Error { add { } remove { } }

    public event EventHandler? DefaultDeviceChanged { add { } remove { } }

    public void Dispose() { }
}
