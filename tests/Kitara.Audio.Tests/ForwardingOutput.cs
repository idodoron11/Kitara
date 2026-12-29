namespace Kitara.Audio.Tests;

/// <summary>Another output, which stays the test's to dispose. A test derives from it to change one thing.</summary>
internal abstract class ForwardingOutput(IAudioOutput inner) : IAudioOutput
{
    public AudioOutputResult Open(AudioFormat format) => inner.Open(format);

    public AudioFormat Format => inner.Format;

    public AudioOutputResult Start() => inner.Start();

    public AudioOutputResult Stop() => inner.Stop();

    public void Close() => inner.Close();

    public virtual int Write(ReadOnlySpan<float> interleavedFrames) => inner.Write(interleavedFrames);

    public virtual int Flush(ReadOnlySpan<float> replacement = default) => inner.Flush(replacement);

    public void SetVolume(double gain) => inner.SetVolume(gain);

    public void FadeOut(TimeSpan length) => inner.FadeOut(length);

    public void FadeIn(TimeSpan length) => inner.FadeIn(length);

    public bool IsFadedOut => inner.IsFadedOut;

    public long FramesConsumed => inner.FramesConsumed;

    public long ReadPosition => inner.ReadPosition;

    public void MarkEndOfStream() => inner.MarkEndOfStream();

    public long UnderrunFrames => inner.UnderrunFrames;

    public event EventHandler<AudioOutputErrorEventArgs>? DeviceLost { add => inner.DeviceLost += value; remove => inner.DeviceLost -= value; }

    public event EventHandler<AudioOutputErrorEventArgs>? Error { add => inner.Error += value; remove => inner.Error -= value; }

    public void Dispose() { }
}
