namespace Kitara.Audio.Tests;

/// <summary>A hand-written output for a machine with no output device: every open fails.</summary>
public sealed class NoDeviceOutput : IAudioOutput
{
    public AudioOutputResult Open(AudioFormat format) => new(AudioOutputError.NoOutputDevice, default);

    public AudioFormat Format => default;

    public AudioOutputResult Start() => new(AudioOutputError.NotOpen, default);

    public AudioOutputResult Stop() => new(AudioOutputError.NotOpen, default);

    public void Close() { }

    public int Write(ReadOnlySpan<float> interleavedFrames, int deck = 0) => 0;

    public int Flush(ReadOnlySpan<float> replacement = default, int deck = 0) => 0;

    public void SetVolume(double gain) { }

    public void FadeOut(TimeSpan length) { }

    public void FadeIn(TimeSpan length) { }

    public bool IsFadedOut => false;

    public long FramesConsumed => 0;

    public long ReadPosition(int deck) => 0;

    public void MarkEndOfStream(int deck = 0, bool isComplete = true) { }

    public int SetJoin(bool joins) => 0;

    public void PlayDeck(int deck) { }

    public int PlayingDeck => 0;

    public long UnderrunFrames => 0;

    public event EventHandler<AudioOutputErrorEventArgs>? DeviceLost { add { } remove { } }

    public event EventHandler<AudioOutputErrorEventArgs>? Error { add { } remove { } }

    public void Dispose() { }
}
