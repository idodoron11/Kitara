namespace Kitara.Audio.Tests;

/// <summary>
/// Knows how much is in the decks, and lets a test listen to a move to another device without a clock: what plays is taken
/// when the output is told to fall silent, on the thread that tells it, and not before or after that.
/// </summary>
internal class ListenedOutput(IAudioOutput inner) : ForwardingOutput(inner)
{
    private readonly long[] _written = new long[2];
    private readonly bool[] _ended = new bool[2];

    /// <summary>Takes the next frames, as a device does, and returns how many there were. Null, or 0 of them: the output gets no further.</summary>
    public Func<int>? Listen { get; set; }

    public override void Silence()
    {
        base.Silence();
        while (!IsSilenced && Listen?.Invoke() > 0) { }
    }

    /// <summary>Whether so many frames of what is heard are there, or all that is to come. So it is when closed, too.</summary>
    public bool HasFrames(int frames) => Format == default || (HasFramesIn(PlayingDeck, frames) && (!IsOverlapping || HasFramesIn(1 - PlayingDeck, frames)));

    protected virtual bool HasFramesIn(int deck, int frames) => Volatile.Read(ref _ended[deck]) || LeftIn(deck) >= frames;

    /// <summary>How many frames wait in the deck.</summary>
    public long LeftIn(int deck) => Volatile.Read(ref _written[deck]) - ReadPosition(deck);

    public override AudioOutputResult Open(AudioFormat format, AudioDevice? device)
    {
        Clear();
        return base.Open(format, device);
    }

    public override AudioOutputResult Reopen(AudioDevice? device, int sampleRate, bool isExclusive)
    {
        Clear();
        return base.Reopen(device, sampleRate, isExclusive);
    }

    private void Clear()
    {
        for (var deck = 0; deck < 2; deck++)
        {
            Volatile.Write(ref _written[deck], 0);
            Volatile.Write(ref _ended[deck], false);
        }
    }

    public override int Write(ReadOnlySpan<float> interleavedFrames, int deck) => Wrote(base.Write(interleavedFrames, deck), deck);

    public override int Flush(ReadOnlySpan<float> replacement, int deck) => Wrote(base.Flush(replacement, deck), deck);

    private int Wrote(int frames, int deck)
    {
        Volatile.Write(ref _ended[deck], false);
        Volatile.Write(ref _written[deck], _written[deck] + frames);
        return frames;
    }

    public override void MarkEndOfStream(int deck, bool isComplete)
    {
        base.MarkEndOfStream(deck, isComplete);
        Volatile.Write(ref _ended[deck], true);
    }
}
