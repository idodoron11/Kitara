using Microsoft.Extensions.Logging;

namespace Kitara.Audio;

/// <summary>
/// The product <see cref="IAudioEngine"/>: one producer thread for the open file ("kitara-producer")
/// decodes with Kitara's FFmpeg and keeps the output's ring full. Shared mode: the output opens at
/// the device's own rate and Kitara resamples to it.
/// </summary>
public sealed partial class AudioEngine : IAudioEngine
{
    private const int Channels = 2;

    // At most KA_RING_SPARE_FRAMES (native/src/ka_ring.h): a seek hands its first chunk over in one
    // step, and over a full ring no more than that fits.
    private const int ChunkFrames = 4096;

    private readonly IAudioOutput _output;
    private readonly ILogger<AudioEngine> _logger;
    private FFmpegDecoder? _decoder;
    private Producer? _producer;
    private Prepared? _prepared; // what plays once SwitchToPrepared is called
    private volatile int _fadesOut; // asked for so far
    private volatile bool _isCut; // the last one is over in milliseconds, and something waits for that
    private int _fadesReported; // of those; the producers', of which one runs at a time
    private volatile int _sampleRate;
    private volatile string? _path;
    private readonly Lock _scanLock = new();
    private CancellationTokenSource? _scan; // the open file's length count, while it runs
    private readonly List<Thread> _countThreads = []; // that count's and those of earlier files that may still run; the controlling thread's

    // Position = the frame a seek landed on + frames the consumer has passed since the flush.
    private readonly Lock _positionLock = new();
    private long _segmentFrame;   // output frame (from the file's start) the current segment starts at
    private long _segmentWritten; // frames written to the output before the segment's first frame

    public AudioEngine(IAudioOutput output, ILogger<AudioEngine> logger)
    {
        _output = output;
        _logger = logger;
        _output.DeviceLost += OnDeviceLost;
        _output.Error += OnOutputError;
    }

    public event EventHandler? Ended;

    public event EventHandler<AudioFailedEventArgs>? Failed;

    public event EventHandler<TimeSpan>? DurationChanged;

    public event EventHandler? FadedOut;

    public bool IsFadedOut => _output.IsFadedOut;

    public bool HasEnded => _producer?.HasEnded ?? false;

    public TimeSpan Position
    {
        get
        {
            var rate = _sampleRate;
            if (rate == 0) return TimeSpan.Zero;
            long frame, written;
            lock (_positionLock) (frame, written) = (_segmentFrame, _segmentWritten);
            // Before the consumer applies a flush it is still in the frames written before it.
            frame += Math.Max(0, _output.ReadPosition - written);
            return new TimeSpan((long)((Int128)frame * TimeSpan.TicksPerSecond / rate));
        }
    }

    public AudioOpenResult Open(string path)
    {
        Close();

        var opened = FFmpegDecoder.Open(path, out var decoder);
        if (!opened.Succeeded) return OpenFailed(path, opened);

        var output = _output.Open(new AudioFormat(0, Channels));
        if (!output.Succeeded)
        {
            decoder!.Dispose();
            return OpenFailed(path, AudioOpenResult.Failed(
                output.Error == AudioOutputError.NoOutputDevice ? AudioError.NoOutputDevice : AudioError.OutputFailed,
                $"The output device could not be opened ({output.Error})."));
        }
        LogOutputOpened(_logger, output.Format.SampleRate, output.Format.Channels);

        var configured = ConfigureDecoder(path, decoder!, output.Format.SampleRate);
        if (!configured.Succeeded)
        {
            _output.Close();
            return OpenFailed(path, configured);
        }

        _decoder = decoder!;
        lock (_positionLock) (_segmentFrame, _segmentWritten) = (0, 0);
        _sampleRate = output.Format.SampleRate;
        _path = path;

        // Fill the ring before returning, so the first frame is ready the moment Play starts the output.
        // A file that fails here (damaged from its first frames) fails the open rather than play.
        _producer = new Producer(this, path, _decoder);
        var prefill = _producer.Prefill();
        if (prefill is not null)
        {
            _producer = null;
            Close();
            return OpenFailed(path, prefill);
        }
        _producer.Start();
        CountLengthIfEstimated(path, _decoder);
        return opened;
    }

    /// <summary>Has the decoder make frames for the output, or disposes it.</summary>
    private AudioOpenResult ConfigureDecoder(string path, FFmpegDecoder decoder, int outputRate)
    {
        var configured = decoder.ConfigureOutput(outputRate, Channels);
        if (!configured.Succeeded)
        {
            decoder.Dispose();
            return configured;
        }

        var info = decoder.Info;
        LogFileOpened(_logger, path, info.Codec, info.SampleRate, info.Channels, info.Duration, outputRate, decoder.Resampler);
        return configured;
    }

    public AudioOpenResult Prepare(string path)
    {
        if (_decoder is null) throw new InvalidOperationException("Only while a file is open can another be prepared.");
        DropPrepared();
        CancelLengthCount(); // from here on a length is of the prepared file

        var opened = FFmpegDecoder.Open(path, out var decoder);
        if (!opened.Succeeded) return OpenFailed(path, opened);
        var configured = ConfigureDecoder(path, decoder!, _sampleRate);
        if (!configured.Succeeded) return OpenFailed(path, configured);
        var producer = new Producer(this, path, decoder!);
        if (producer.DecodeFirst() is { } failed)
        {
            decoder!.Dispose();
            return OpenFailed(path, failed);
        }

        _prepared = new Prepared(path, decoder!, producer, 0);
        CountLengthIfEstimated(path, decoder!);
        return opened;
    }

    public void PrepareSeek(TimeSpan position)
    {
        if (_decoder is null || _producer is null) return;
        if (position < TimeSpan.Zero) position = TimeSpan.Zero;
        DropPrepared();
        // The decoder goes to the new place; what the ring holds of the old one plays meanwhile.
        _producer.StopAndJoin();
        _producer = _producer.WithoutDecoding();
        _producer.Start();
        LogSeek(_logger, position);
        var frame = (long)((Int128)position.Ticks * _sampleRate / TimeSpan.TicksPerSecond);
        _prepared = new Prepared(_path!, _decoder, new Producer(this, _path!, _decoder), frame);
        _prepared.Producer.SeekAndDecode(position);
        _output.MarkEndOfStream(); // of the old place
    }

    public void SwitchToPrepared()
    {
        if (_prepared is not { } prepared || _producer is null || _decoder is null)
            throw new InvalidOperationException("Nothing is prepared.");
        _producer.StopAndJoin();
        var written = _producer.FramesWritten;
        if (prepared.Decoder != _decoder)
        {
            _decoder.Dispose();
            LogClosed(_logger, _path ?? "");
        }

        (_decoder, _producer, _path, _prepared) = (prepared.Decoder, prepared.Producer, prepared.Path, null);
        lock (_positionLock) (_segmentFrame, _segmentWritten) = (prepared.Frame, written);
        // What is decoded takes the place of what the output holds in one step: the device's next read
        // finds the new frames. The rest is left to the producer, so a slow disk doesn't hold up Play.
        _producer.FlushOutput(written);
        _producer.Start();
    }

    private void DropPrepared()
    {
        if (_prepared?.Decoder != _decoder) _prepared?.Decoder.Dispose();
        _prepared = null;
    }

    private void CountLengthIfEstimated(string path, FFmpegDecoder decoder)
    {
        if (decoder.Info.DurationEstimated) StartLengthCount(path, decoder.StreamIndex);
    }

    private void CancelLengthCount()
    {
        lock (_scanLock)
        {
            _scan?.Cancel();
            _scan = null;
        }
    }

    /// <summary>Counts the exact length on a background thread and reports it unless the file was closed first.</summary>
    private void StartLengthCount(string path, int stream)
    {
        var scan = new CancellationTokenSource();
        lock (_scanLock) _scan = scan;
        var thread = new Thread(() =>
        {
            LogCountingLength(_logger, path);
            var exact = FFmpegDecoder.PacketDuration(path, stream, scan.Token);
            if (exact is null) return;
            // Under the lock, so Close cannot finish (and another file open) between the check and the event.
            lock (_scanLock)
            {
                if (scan.IsCancellationRequested) return;
                LogLengthCounted(_logger, path, exact.Value);
                DurationChanged?.Invoke(this, exact.Value);
            }
        }) { IsBackground = true, Name = "kitara-length-count" }; // not a low priority: Start and Close wait for it
        _countThreads.RemoveAll(count => !count.IsAlive);
        _countThreads.Add(thread);
        thread.Start();
    }

    /// <summary>Waits until no length count, cancelled before, has its file open.</summary>
    private void JoinLengthCounts()
    {
        foreach (var count in _countThreads) count.Join();
        _countThreads.Clear();
    }

    public AudioError Play(TimeSpan fadeIn = default)
    {
        _isCut = false;
        _output.FadeIn(fadeIn);
        return Transport(_output.Start, LogStarted);
    }

    public void FadeOut(TimeSpan length)
    {
        _output.FadeOut(length);
        _isCut = length == TimeSpan.Zero;
        _fadesOut++; // after it: the producer then never takes the end of an earlier fade for this one's
    }

    public AudioError Pause() => Transport(_output.Stop, LogPaused);

    /// <summary>Starts or stops the output (the ring keeps its frames) and logs the result.</summary>
    private AudioError Transport(Func<AudioOutputResult> action, Action<ILogger, AudioOutputError> log)
    {
        if (_decoder is null) return AudioError.OutputFailed;
        var result = action();
        log(_logger, result.Error);
        return result.Succeeded ? AudioError.None : AudioError.OutputFailed;
    }

    public void Seek(TimeSpan position)
    {
        if (_decoder is null) return;
        PrepareSeek(position);
        SwitchToPrepared();
    }

    public void SetVolume(double gain) => _output.SetVolume(gain);

    public void Close()
    {
        if (Thread.CurrentThread == _producer?.Thread || _countThreads.Contains(Thread.CurrentThread))
            throw new InvalidOperationException("Close the engine from the controlling thread, not from an Audio event handler.");
        _producer?.StopAndJoin();
        _producer = null;
        _isCut = false;
        DropPrepared();
        CancelLengthCount();
        if (_decoder is not null)
        {
            _output.Stop();
            _output.Close();
            _decoder.Dispose();
            _decoder = null;
            _sampleRate = 0;
            LogClosed(_logger, _path ?? "");
            _path = null;
        }
        JoinLengthCounts(); // last: the sound has stopped by now, also when a slow disk holds a count up
    }

    public void Dispose()
    {
        Close();
        _output.DeviceLost -= OnDeviceLost;
        _output.Error -= OnOutputError;
    }

    private AudioOpenResult OpenFailed(string path, AudioOpenResult result)
    {
        LogOpenFailed(_logger, path, result.Error, result.Message ?? "");
        return result;
    }

    private void OnDeviceLost(object? sender, AudioOutputErrorEventArgs e)
    {
        LogDeviceLost(_logger, e.Message);
        RaiseFailed(AudioError.DeviceLost, e.Message);
    }

    private void OnOutputError(object? sender, AudioOutputErrorEventArgs e)
    {
        LogOutputError(_logger, e.Message);
        RaiseFailed(AudioError.OutputFailed, e.Message);
    }

    private void RaiseFailed(AudioError error, string message) => Failed?.Invoke(this, new AudioFailedEventArgs(error, message));

    /// <summary>A file, or another place in the open one, whose first frames are decoded.</summary>
    /// <param name="Decoder">The open file's own when it is a place in that.</param>
    /// <param name="Frame">Where in the file the producer's first frame is.</param>
    private sealed record Prepared(string Path, FFmpegDecoder Decoder, Producer Producer, long Frame);

    /// <summary>The producer for one open file: decode, write, and notice the end of a fade out and of the file, once the output has consumed it all.</summary>
    private sealed class Producer(AudioEngine engine, string path, FFmpegDecoder decoder)
    {
        private readonly float[] _buffer = new float[ChunkFrames * Channels];
        private int _offset, _frames;
        private bool _endOfFile, _finished;
        private long _framesWritten; // since the output opened, also by the producers before
        private readonly ManualResetEventSlim _stopRequested = new(false, spinCount: 0);
        private volatile bool _ended;

        public Thread? Thread { get; private set; }

        public bool HasEnded => _ended;

        /// <summary>Frames written to the output since it opened. Read only while the thread is stopped.</summary>
        public long FramesWritten => _framesWritten;

        /// <summary>Seeks the decoder and decodes the first chunk, writing nothing. A failure is reported, and nothing follows then.</summary>
        public void SeekAndDecode(TimeSpan position)
        {
            try
            {
                decoder.Seek(position);
                Decode();
            }
            catch (Exception ex)
            {
                Fail(ex);
            }
        }

        /// <summary>Decodes the first chunk, writing nothing. Null, or why that failed.</summary>
        public AudioOpenResult? DecodeFirst() => FailureOf(Decode);

        /// <summary>Flushes the output, with what is decoded and not written yet in place of what it held.</summary>
        /// <param name="written">Frames written to the output before.</param>
        public void FlushOutput(long written)
        {
            _framesWritten = written;
            Wrote(engine._output.Flush(Pending));
        }

        /// <summary>One to go on from this stopped one, which only notices ends: the decoder is no longer its own.</summary>
        public Producer WithoutDecoding() => new(engine, path, decoder) { _framesWritten = _framesWritten, _finished = true, _ended = _ended, _endOfFile = true };

        /// <summary>Writes until the ring is full or the file ends. Null, or why decoding failed.</summary>
        public AudioOpenResult? Prefill() => FailureOf(() =>
        {
            while (Pump()) { }
        });

        private static AudioOpenResult? FailureOf(Action decoding)
        {
            try
            {
                decoding();
                return null;
            }
            catch (Exception ex)
            {
                return AudioOpenResult.Failed(ex is AudioDecodeException decode ? decode.Error : AudioError.CorruptFile, ex.Message);
            }
        }

        public void Start()
        {
            Thread = new Thread(Run) { IsBackground = true, Name = "kitara-producer", Priority = ThreadPriority.AboveNormal };
            Thread.Start();
        }

        public void StopAndJoin()
        {
            _stopRequested.Set();
            Thread?.Join();
        }

        private void Run()
        {
            while (!_stopRequested.IsSet)
            {
                try
                {
                    ReportEnds();
                    if (Pump()) continue;
                }
                catch (Exception ex)
                {
                    Fail(ex); // and goes on: what is in the ring still plays, and may fade out
                }

                // A wait can take 15 ms, which after a cut would be silence that a listener hears.
                if (engine._isCut && engine._fadesOut != engine._fadesReported) Thread.Yield();
                else _stopRequested.Wait(5);
            }
        }

        /// <summary>Raises what the output has reached since the last time: the end of the file, then that of a fade out.</summary>
        private void ReportEnds()
        {
            if (_endOfFile && _frames == 0 && !_finished && engine._output.ReadPosition >= _framesWritten)
            {
                _finished = _ended = true;
                LogEnded(engine._logger, path);
                engine.Ended?.Invoke(engine, EventArgs.Empty);
            }

            var fades = engine._fadesOut; // before asking about the last one
            if (fades == engine._fadesReported || !engine.IsFadedOut) return;
            engine._fadesReported = fades;
            engine.FadedOut?.Invoke(engine, EventArgs.Empty);
        }

        /// <summary>One step: decode a chunk if none is pending, write what fits. True if frames moved.</summary>
        private bool Pump()
        {
            Decode();
            if (_frames == 0) return false;
            return Wrote(engine._output.Write(Pending)) > 0;
        }

        private ReadOnlySpan<float> Pending => _buffer.AsSpan(_offset * Channels, _frames * Channels);

        private int Wrote(int frames)
        {
            _offset += frames;
            _frames -= frames;
            _framesWritten += frames;
            return frames;
        }

        /// <summary>Decodes the next chunk if none is pending; at the end of the file, marks the end of stream.</summary>
        private void Decode()
        {
            if (_frames != 0 || _endOfFile) return;
            _offset = 0;
            _frames = decoder.Read(_buffer);
            if (_frames > 0) return;
            _endOfFile = true;
            engine._output.MarkEndOfStream();
        }

        /// <summary>Reports the failure, after which nothing more is decoded; of no interest once another takes over.</summary>
        private void Fail(Exception ex)
        {
            if (_stopRequested.IsSet) return;
            _endOfFile = _finished = true;
            _frames = 0;
            engine._output.MarkEndOfStream();
            if (ex is AudioDecodeException decode)
            {
                LogDecodeFailed(engine._logger, path, decode.Message);
                engine.RaiseFailed(decode.Error, decode.Message);
            }
            else
            {
                LogProducerCrashed(engine._logger, ex, path);
                engine.RaiseFailed(AudioError.CorruptFile, ex.Message);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Output opened: {SampleRate} Hz, {Channels} ch, f32, shared mode")]
    private static partial void LogOutputOpened(ILogger logger, int sampleRate, int channels);

    [LoggerMessage(Level = LogLevel.Information, Message = "Opened {Path}: {Codec}, {SampleRate} Hz, {Channels} ch, {Duration}; output {OutputRate} Hz, resampler {Resampler}")]
    private static partial void LogFileOpened(ILogger logger, string path, string codec, int sampleRate, int channels, TimeSpan duration, int outputRate, string resampler);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not open {Path}: {Error} ({Detail})")]
    private static partial void LogOpenFailed(ILogger logger, string path, AudioError error, string detail);

    [LoggerMessage(Level = LogLevel.Error, Message = "Decoding {Path} failed: {Detail}")]
    private static partial void LogDecodeFailed(ILogger logger, string path, string detail);

    [LoggerMessage(Level = LogLevel.Error, Message = "The producer thread failed while playing {Path}")]
    private static partial void LogProducerCrashed(ILogger logger, Exception exception, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Output device lost: {Detail}")]
    private static partial void LogDeviceLost(ILogger logger, string detail);

    [LoggerMessage(Level = LogLevel.Error, Message = "Output device error: {Detail}")]
    private static partial void LogOutputError(ILogger logger, string detail);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Output started ({Result})")]
    private static partial void LogStarted(ILogger logger, AudioOutputError result);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Output stopped for pause ({Result})")]
    private static partial void LogPaused(ILogger logger, AudioOutputError result);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Seek to {Position}; ring flushed")]
    private static partial void LogSeek(ILogger logger, TimeSpan position);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Every frame of {Path} was played")]
    private static partial void LogEnded(ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Counting the exact length of {Path}")]
    private static partial void LogCountingLength(ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Counted the exact length of {Path}: {Duration}")]
    private static partial void LogLengthCounted(ILogger logger, string path, TimeSpan duration);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Closed {Path}")]
    private static partial void LogClosed(ILogger logger, string path);
}
