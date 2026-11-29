// PROTOTYPE (audio engine spike) - throwaway, never merged.
// The producer: one C# thread decodes, crossfades (DSP) and pushes float frames into
// the native ring. The ring is the only hand-off to the audio thread.
using System.Diagnostics;

namespace Spike;

public sealed unsafe class Player : IDisposable
{
    public readonly nint E;
    readonly object _deviceLock = new();
    readonly List<string> _queue;
    Thread? _producer;
    volatile bool _quit, _skip;

    public int DeviceIndex = -1;
    public bool Exclusive;
    public bool PreferTrackRate = true;
    public int CrossfadeMs;
    public uint PeriodMs = 10;
    public int OutRate { get; private set; }
    public volatile bool Finished;
    public volatile string NowDecoding = "";

    // Track starts in "stream frame" space (frames written to the ring since the last flush base).
    readonly List<(long start, int track, string info)> _starts = new();
    long _written, _playedBase;
    public readonly List<string> Log = new();

    readonly uint _ringMs;
    readonly HashSet<(int device, int rate)> _refused = new();
    public Player(List<string> queue, uint ringMs = 1000)
    {
        _queue = queue;
        _ringMs = ringMs;
        // Ring sized for the worst rate we expect (384 kHz); it is just memory.
        E = Native.ka_create(Decoder.Channels, (uint)(384_000 * ringMs / 1000));
        if (E == 0) throw new InvalidOperationException("ka_create failed (no audio backend?)");
    }

    public void Say(string s) { lock (Log) Log.Add($"[{DateTime.Now:HH:mm:ss.fff}] {s}"); }

    public int OpenDevice(int index, uint rate)
    {
        lock (_deviceLock)
        {
            int r = Native.ka_open(E, index, rate, Exclusive ? 1 : 0, PeriodMs, PreferTrackRate ? 1 : 0);
            var s = Native.Stats(E);
            if (r != 0) { Say($"open device {index} rate {rate} excl={Exclusive} FAILED: ma_result {r}"); return r; }
            DeviceIndex = index;
            if (rate != 0 && s.DeviceSampleRate != s.ClientSampleRate && s.Exclusive == 1)
            {
                // The device refused the track's rate: never let miniaudio's linear resampler run;
                // reopen at the device's rate and let the decoder resample with soxr.
                _refused.Add((index, (int)rate));
                Say($"device refused {rate} Hz in exclusive mode (runs {s.DeviceSampleRate} Hz); reopening at device rate, Kitara resamples");
                r = Native.ka_open(E, index, s.DeviceSampleRate, 1, PeriodMs, PreferTrackRate ? 1 : 0);
                s = Native.Stats(E);
                if (r != 0) { Say($"reopen FAILED: ma_result {r}"); return r; }
            }
            OutRate = (int)s.ClientSampleRate;
            Say($"opened '{s.DeviceName}' [{s.Backend}] {(s.Exclusive == 1 ? "EXCLUSIVE" : "shared")} " +
                $"client {s.ClientSampleRate} Hz -> device {s.DeviceSampleRate} Hz {KaStats.FormatName(s.DeviceFormat)} x{s.DeviceChannels}, " +
                $"period {s.PeriodFrames} frames x{s.Periods}");
            return 0;
        }
    }

    /// <summary>Device switch while playing: the ring keeps its frames, so playback resumes at the next buffered frame.</summary>
    public void SwitchDevice(int index)
    {
        var sw = Stopwatch.StartNew();
        var before = Native.Stats(E);
        OpenDevice(index, (uint)OutRate);  // keep the ring's rate; the device converts if its rate differs
        var after = Native.Stats(E);
        Say($"device switch took {sw.ElapsedMilliseconds} ms; ring held {before.RingFill} frames " +
            $"({before.RingFill * 1000.0 / Math.Max(1, OutRate):F0} ms) across the switch" +
            (after.DeviceSampleRate != after.ClientSampleRate ? $"; NOTE device runs {after.DeviceSampleRate} Hz, miniaudio resamples until next track" : ""));
    }

    public void Start()
    {
        _producer = new Thread(Produce) { Name = "kitara-producer", IsBackground = true, Priority = ThreadPriority.AboveNormal };
        _producer.Start();
    }

    public void Skip() => _skip = true;

    void Produce()
    {
        float[] tail = Array.Empty<float>();
        int tailFrames = 0;
        float[] lastFrame = new float[2];
        bool haveLast = false;
        try
        {
            for (int t = 0; t < _queue.Count && !_quit; t++)
            {
                NowDecoding = Path.GetFileName(_queue[t]);
                var dec = new Decoder(_queue[t], OutRate);

                // Exclusive mode: run the device at the track's rate (bit-perfect path).
                if (Exclusive && PreferTrackRate && dec.SourceRate != OutRate && !_refused.Contains((DeviceIndex, dec.SourceRate)))
                {
                    DrainRing();
                    OpenDevice(DeviceIndex, (uint)dec.SourceRate);
                    _playedBase = (long)Native.Stats(E).FramesPlayed; _written = 0; lock (_starts) _starts.Clear();
                    haveLast = false; tailFrames = 0;
                    dec.Dispose();
                    dec = new Decoder(_queue[t], OutRate);
                }

                string info = $"{dec.Codec} {dec.SourceRate} Hz {dec.SourceFormat} x{dec.SourceChannels} -> {OutRate} Hz (resampler {dec.Resampler})";
                lock (_starts) _starts.Add((_written - (CrossfadeMs > 0 ? tailFrames : 0), t, info));
                Say($"track {t + 1}: {Path.GetFileName(_queue[t])}: {info}");

                int cfFrames = CrossfadeMs * OutRate / 1000;
                var chunk = new float[4096 * Decoder.Channels];
                bool first = true;

                // Crossfade: mix the held-back tail of the previous track with this track's head.
                if (cfFrames > 0 && tailFrames > 0)
                {
                    var head = new float[tailFrames * Decoder.Channels];
                    int hn = ReadFully(dec, head);
                    int mix = tailFrames;
                    for (int i = 0; i < mix; i++)
                    {
                        double x = (i + 0.5) / mix;
                        float gOut = (float)Math.Cos(x * Math.PI / 2), gIn = (float)Math.Sin(x * Math.PI / 2);
                        for (int c = 0; c < Decoder.Channels; c++)
                        {
                            int k = i * Decoder.Channels + c;
                            tail[k] = tail[k] * gOut + (i < hn ? head[k] * gIn : 0f);
                        }
                    }
                    Push(tail, mix);
                    Say($"crossfade into track {t + 1}: {mix} frames ({mix * 1000.0 / OutRate:F0} ms, equal-power)");
                    tailFrames = 0; first = false;
                }

                // Pump. In crossfade mode hold back the last cfFrames as the next tail.
                var hold = new float[(cfFrames + 4096) * Decoder.Channels];
                int holdFrames = 0;
                while (!_quit)
                {
                    if (_skip) break;
                    int n = dec.Read(chunk);
                    if (n == 0) break;
                    if (first && haveLast && cfFrames == 0)
                    {
                        float d0 = Math.Abs(chunk[0] - lastFrame[0]), d1 = Math.Abs(chunk[1] - lastFrame[1]);
                        Say($"gapless join into track {t + 1}: |Δ| L={d0:F4} R={d1:F4} " +
                            (Math.Max(d0, d1) < 0.1 ? "(continuous)" : "(JUMP: audible click if the material is continuous)"));
                    }
                    first = false;
                    if (cfFrames == 0) { Push(chunk, n); continue; }
                    Array.Copy(chunk, 0, hold, holdFrames * Decoder.Channels, n * Decoder.Channels);
                    holdFrames += n;
                    if (holdFrames > cfFrames)
                    {
                        int outN = holdFrames - cfFrames;
                        Push(hold, outN);
                        Array.Copy(hold, outN * Decoder.Channels, hold, 0, cfFrames * Decoder.Channels);
                        holdFrames = cfFrames;
                    }
                }
                if (_skip)
                {
                    _skip = false;
                    Native.ka_flush(E);
                    _playedBase = (long)Native.Stats(E).FramesPlayed; _written = 0; lock (_starts) _starts.Clear();
                    haveLast = false; tailFrames = 0;
                    Say($"skip: flushed ring, track {t + 1} abandoned after {dec.FramesOut} frames");
                    dec.Dispose();
                    continue;
                }
                if (cfFrames > 0) { tail = hold; tailFrames = holdFrames; }
                if (_written > 0 && cfFrames == 0) { haveLast = true; }
                Say($"track {t + 1} decoded: {dec.FramesOut} frames ({dec.FramesOut / (double)OutRate:F4} s at {OutRate} Hz)");
                dec.Dispose();
            }
            if (tailFrames > 0) Push(tail, tailFrames);
            DrainRing();
        }
        catch (Exception ex) { Say("PRODUCER ERROR: " + ex.Message); }
        Finished = true;

        void Push(float[] buf, int frames)
        {
            int off = 0;
            Native.ka_set_expect_data(E, 1);
            fixed (float* p = buf)
            {
                while (off < frames && !_quit)
                {
                    // Logical ring size: ringMs at the *current* rate (the native ring is sized for 384 kHz).
                    long room = (long)OutRate * _ringMs / 1000 - Native.Stats(E).RingFill;
                    uint w = 0;
                    if (room > 0)
                        lock (_deviceLock) w = Native.ka_write(E, p + off * Decoder.Channels, (uint)Math.Min(frames - off, room));
                    off += (int)w;
                    if (off < frames) Thread.Sleep(5);
                }
            }
            if (frames > 0) { lastFrame[0] = buf[(frames - 1) * 2]; lastFrame[1] = buf[(frames - 1) * 2 + 1]; }
            _written += frames;
        }
    }

    static int ReadFully(Decoder d, float[] buf)
    {
        int total = 0, want = buf.Length / Decoder.Channels;
        while (total < want)
        {
            int n = d.Read(buf.AsSpan(total * Decoder.Channels));
            if (n == 0) break;
            total += n;
        }
        return total;
    }

    void DrainRing()
    {
        Native.ka_set_expect_data(E, 0);  // end of material: trailing silence is not an underrun
        while (!_quit && Native.Stats(E).RingFill > 0) Thread.Sleep(5);
    }

    public (int track, double seconds, string info) Position()
    {
        long played = (long)Native.Stats(E).FramesPlayed - _playedBase;
        lock (_starts)
        {
            for (int i = _starts.Count - 1; i >= 0; i--)
                if (played >= _starts[i].start)
                    return (_starts[i].track, (played - _starts[i].start) / (double)Math.Max(1, OutRate), _starts[i].info);
        }
        return (-1, 0, "");
    }

    public void Dispose()
    {
        _quit = true;
        _producer?.Join(2000);
        Native.ka_destroy(E);
    }
}
