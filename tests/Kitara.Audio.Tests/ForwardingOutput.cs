namespace Kitara.Audio.Tests;

/// <summary>Another output, which stays the test's to dispose. A test derives from it to change one thing.</summary>
internal abstract class ForwardingOutput(IAudioOutput inner) : IAudioOutput
{
    public virtual IReadOnlyList<AudioDevice>? ListDevices() => inner.ListDevices();

    public virtual AudioOutputResult Open(AudioFormat format, AudioDevice? device) => inner.Open(format, device);

    public virtual void Silence() => inner.Silence();

    public bool IsSilenced => inner.IsSilenced;

    public virtual AudioOutputResult Reopen(AudioDevice? device, int sampleRate, bool isExclusive) => inner.Reopen(device, sampleRate, isExclusive);

    public bool SupportsExclusive => inner.SupportsExclusive;

    public bool HasDefaultMoved => inner.HasDefaultMoved;

    public bool HasFailed => inner.HasFailed;

    public long Ticks => inner.Ticks;

    public AudioFormat Format => inner.Format;

    public virtual AudioOutputResult Start() => inner.Start();

    public virtual AudioOutputResult Stop() => inner.Stop();

    public virtual void Close() => inner.Close();

    public virtual int Write(ReadOnlySpan<float> interleavedFrames, int deck) => inner.Write(interleavedFrames, deck);

    public virtual int Flush(ReadOnlySpan<float> replacement, int deck) => inner.Flush(replacement, deck);

    public virtual DeckResize ResizeDeck(TimeSpan length, int deck) => inner.ResizeDeck(length, deck);

    public void SetVolume(double gain) => inner.SetVolume(gain);

    public virtual void SetEqualiser(EqualiserCurve? curve, int deck) => inner.SetEqualiser(curve, deck);

    public void FadeOut(TimeSpan length) => inner.FadeOut(length);

    public void FadeIn(TimeSpan length) => inner.FadeIn(length);

    public bool IsFadedOut => inner.IsFadedOut;

    public long FramesConsumed => inner.FramesConsumed;

    public long ReadPosition(int deck) => inner.ReadPosition(deck);

    public virtual void MarkEndOfStream(int deck, bool isComplete = true) => inner.MarkEndOfStream(deck, isComplete);

    public int SetJoin(bool joins) => inner.SetJoin(joins);

    public int SetOverlappingJoin(long start, int frames, int fadeInFrames) => inner.SetOverlappingJoin(start, frames, fadeInFrames);

    public virtual bool IsOverlapping => inner.IsOverlapping;

    public void EndOverlap() => inner.EndOverlap();

    public void PlayDeck(int deck) => inner.PlayDeck(deck);

    public int PlayingDeck => inner.PlayingDeck;

    public long UnderrunFrames => inner.UnderrunFrames;

    public event EventHandler<AudioOutputErrorEventArgs>? DeviceLost { add => inner.DeviceLost += value; remove => inner.DeviceLost -= value; }

    public event EventHandler<AudioOutputErrorEventArgs>? Error { add => inner.Error += value; remove => inner.Error -= value; }

    public event EventHandler? DefaultDeviceChanged { add => inner.DefaultDeviceChanged += value; remove => inner.DefaultDeviceChanged -= value; }

    public void Dispose() { }
}

/// <summary>The capture output as a device that runs at <see cref="Rate"/>; at 0, at the rate it has by itself.</summary>
internal sealed class AtRate(CaptureAudioOutput capture) : ForwardingOutput(capture)
{
    public int Rate { get; set; }

    public override AudioOutputResult Open(AudioFormat format, AudioDevice? device) => base.Open(format with { SampleRate = Rate }, device);
}
