using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

namespace Kitara.Audio;

/// <summary>A decode failure in the middle of a file, with its typed error and FFmpeg's message.</summary>
internal sealed class AudioDecodeException(AudioError error, string message) : Exception(message)
{
    public AudioError Error { get; } = error;
}

/// <summary>
/// Decodes one file's best audio stream with Kitara's FFmpeg and converts it to interleaved f32 at
/// the output's rate and channel count (<see cref="Resampler"/>: soxr when FFmpeg has it, else swr). Encoder delay and
/// padding are trimmed by FFmpeg's defaults. Not thread-safe: one thread uses it at a time.
/// </summary>
internal sealed unsafe class FFmpegDecoder : IDisposable
{
    private AVFormatContext* _format;
    private AVCodecContext* _codec;
    private SwrContext* _swr;       // to f32 and the output's channels, at the file's rate
    private Resampler? _resampler;  // from there to the output's rate; null while the rates match
    private float[] _converted = []; // on its way to the resampler
    private AVPacket* _packet;
    private AVFrame* _frame;
    private readonly int _stream;
    private readonly GCHandle _interrupt; // the token that ends every read of the file
    private int _outChannels;
    private bool _demuxEnded, _decoderEnded, _resamplerDrained;
    private float[] _pending = new float[8192 * 2];
    private int _pendingOffset, _pendingFrames;
    private long _framesDecoded;
    private int _damagedPackets;
    private string? _lastDamage;
    private bool _packetHeld;       // _packet was refused with EAGAIN: send it again after draining the decoder
    private long _skipTo = -1;      // after a seek: the first input sample to keep, until reached
    private readonly Queue<long> _earlier = new(); // from where else that can be looked for, when it isn't found from here; empty: what comes is taken for it
    private long _unplaced;         // samples dropped since then because nothing says where they are
    private long? _firstSample;     // where the file's times have the first decoded sample, which is the one at 0; null until that is known
    private long _nextSample = -1;  // where the next decoded frame starts when it carries no timestamp

    private FFmpegDecoder(AVFormatContext* format, int stream, GCHandle interrupt)
    {
        _format = format;
        _stream = stream;
        if (!IsFormat("asf")) _firstSample = 0;
        _interrupt = interrupt;
    }

    public AudioFileInfo Info { get; private set; } = null!;

    /// <summary>The rate of the frames it gives, once <see cref="ConfigureOutput"/> has set that.</summary>
    public int OutputRate { get; private set; }

    /// <summary>"soxr", "swr", or "none" while the rates match.</summary>
    public string ResamplerName { get; private set; } = "none";

    /// <summary>Opens the file and its decoder. The result says why when it cannot.</summary>
    /// <param name="cancel">Ends the opening, and any later read, with an error at the next read of the file: nobody needs it any more.</param>
    public static AudioOpenResult Open(string path, CancellationToken cancel, out FFmpegDecoder? decoder)
    {
        var interrupt = GCHandle.Alloc(cancel);
        var result = Open(path, interrupt, out decoder);
        if (!result.Succeeded) interrupt.Free();
        return result;
    }

    private static AudioOpenResult Open(string path, GCHandle interrupt, out FFmpegDecoder? decoder)
    {
        decoder = null;
        KitaraFFmpeg.EnsureLoaded();
        if (!File.Exists(path)) return AudioOpenResult.Failed(AudioError.UnreadableFile, "The file does not exist.");
        // .m4p is FairPlay-protected AAC; without the keys it cannot be decoded.
        if (string.Equals(Path.GetExtension(path), ".m4p", StringComparison.OrdinalIgnoreCase))
            return AudioOpenResult.Failed(AudioError.ProtectedFile, ProtectedMessage);

        var format = InterruptibleFormat(interrupt);
        var r = ffmpeg.avformat_open_input(&format, path, null, null);
        if (r < 0)
            return AudioOpenResult.Failed(
                r == ffmpeg.AVERROR_INVALIDDATA ? (Recognised(path) ? AudioError.CorruptFile : AudioError.UnsupportedFormat)
                : r == ffmpeg.AVERROR_EOF ? AudioError.CorruptFile
                : AudioError.UnreadableFile,
                ErrorText(r));

        r = ffmpeg.avformat_find_stream_info(format, null);
        if (r < 0)
        {
            ffmpeg.avformat_close_input(&format);
            return AudioOpenResult.Failed(AudioError.CorruptFile, ErrorText(r));
        }

        if (HasProtectedStream(format))
        {
            ffmpeg.avformat_close_input(&format);
            return AudioOpenResult.Failed(AudioError.ProtectedFile, ProtectedMessage);
        }

        AVCodec* codec = null;
        var stream = ffmpeg.av_find_best_stream(format, AVMediaType.AVMEDIA_TYPE_AUDIO, -1, -1, &codec, 0);
        if (stream < 0 || codec == null)
        {
            ffmpeg.avformat_close_input(&format);
            return AudioOpenResult.Failed(AudioError.UnsupportedFormat, stream < 0 ? ErrorText(stream) : "No decoder for the audio stream.");
        }
        var parameters = format->streams[stream]->codecpar;
        if (parameters->sample_rate <= 0 || parameters->ch_layout.nb_channels <= 0)
        {
            // A demuxer took the file but found no usable audio in it: damaged if the file looked
            // like that format, else not audio Kitara knows (a weak, extension-only match).
            var weak = format->probe_score <= AVPROBE_SCORE_STRONG;
            ffmpeg.avformat_close_input(&format);
            return AudioOpenResult.Failed(weak ? AudioError.UnsupportedFormat : AudioError.CorruptFile, "The audio stream has no usable format.");
        }

        var created = new FFmpegDecoder(format, stream, interrupt);
        var result = created.OpenCodec(path, codec);
        if (!result.Succeeded)
        {
            created.Release();
            return result;
        }
        decoder = created;
        return result;
    }

    private const string ProtectedMessage = "The file is protected (DRM) and cannot be played.";

    // Probe scores above this come from the file's content, not just its extension
    // (FFmpeg gives an extension-only match at most AVPROBE_SCORE_EXTENSION / 2 - 1).
    private const int AVPROBE_SCORE_STRONG = ffmpeg.AVPROBE_SCORE_EXTENSION / 2;

    /// <summary>Whether FFmpeg recognises the file's format from its content (so a failure to open it means damage).</summary>
    private static bool Recognised(string path)
    {
        byte[] head;
        try
        {
            using var file = File.OpenRead(path);
            head = new byte[Math.Min(file.Length, 1 << 16) + ffmpeg.AVPROBE_PADDING_SIZE];
            file.ReadExactly(head, 0, head.Length - ffmpeg.AVPROBE_PADDING_SIZE);
        }
        catch (IOException)
        {
            return false;
        }
        var name = Marshal.StringToCoTaskMemUTF8(path);
        try
        {
            fixed (byte* buffer = head)
            {
                var probe = new AVProbeData { filename = (byte*)name, buf = buffer, buf_size = head.Length - ffmpeg.AVPROBE_PADDING_SIZE };
                var score = 0;
                return ffmpeg.av_probe_input_format3(&probe, 1, &score) != null && score > AVPROBE_SCORE_STRONG;
            }
        }
        finally
        {
            Marshal.FreeCoTaskMem(name);
        }
    }

    /// <summary>An audio stream whose sample entry is iTunes' FairPlay 'drms'.</summary>
    private static bool HasProtectedStream(AVFormatContext* format)
    {
        const uint drms = 'd' | 'r' << 8 | 'm' << 16 | (uint)'s' << 24;
        for (var i = 0; i < format->nb_streams; i++)
        {
            var parameters = format->streams[i]->codecpar;
            if (parameters->codec_type == AVMediaType.AVMEDIA_TYPE_AUDIO && parameters->codec_tag == drms) return true;
        }
        return false;
    }

    private AudioOpenResult OpenCodec(string path, AVCodec* codec)
    {
        _codec = ffmpeg.avcodec_alloc_context3(codec);
        var avStream = _format->streams[_stream];
        var r = ffmpeg.avcodec_parameters_to_context(_codec, avStream->codecpar);
        if (r >= 0) r = ffmpeg.avcodec_open2(_codec, codec, null);
        if (r < 0) return AudioOpenResult.Failed(AudioError.UnsupportedFormat, ErrorText(r));
        for (var i = 0; i < _format->nb_streams; i++)
            if (i != _stream) _format->streams[i]->discard = AVDiscard.AVDISCARD_ALL;

        var (duration, estimated) = Duration(path, avStream);
        Info = new AudioFileInfo(
            path,
            ffmpeg.avcodec_get_name(_codec->codec_id),
            _codec->sample_rate,
            _codec->ch_layout.nb_channels,
            duration,
            estimated);
        _packet = ffmpeg.av_packet_alloc();
        _frame = ffmpeg.av_frame_alloc();
        return new AudioOpenResult(AudioError.None, Info, null);
    }

    /// <summary>The audio stream's index in the file (for <see cref="PacketDuration"/>).</summary>
    public int StreamIndex => _stream;

    /// <summary>
    /// The stream's bits per sample (lossless codecs only, else 0) and bit rate in kbit/s (the
    /// stream's, else the whole file's; 0 when neither is known), from the headers (for <see cref="AudioProbe"/>).
    /// </summary>
    public (int BitDepth, int Bitrate) StreamDetails()
    {
        var parameters = _format->streams[_stream]->codecpar;
        var descriptor = ffmpeg.avcodec_descriptor_get(parameters->codec_id);
        var lossless = descriptor != null && (descriptor->props & ffmpeg.AV_CODEC_PROP_LOSSLESS) != 0;
        var bitDepth = !lossless ? 0
            : parameters->bits_per_raw_sample > 0 ? parameters->bits_per_raw_sample
            : parameters->bits_per_coded_sample;
        var bitRate = parameters->bit_rate > 0 ? parameters->bit_rate : _format->bit_rate;
        return (bitDepth, bitRate > 0 ? (int)Math.Round(bitRate / 1000.0) : 0);
    }

    private (TimeSpan Duration, bool Estimated) Duration(string path, AVStream* stream)
    {
        // FFmpeg's Musepack SV8 demuxer counts in blocks of up to 73,728 samples (1.67 s at 44.1 kHz)
        // and rounds down; the stream header holds the exact sample count.
        if (_codec->codec_id == AVCodecID.AV_CODEC_ID_MUSEPACK8 && Musepack8Duration(path) is { } musepack) return (musepack, false);
        // Raw streams (ADTS AAC, MP3 without a Xing header, ...): FFmpeg guesses from the bit rate,
        // which misses for VBR. The engine counts the packets after the open (PacketDuration): that
        // reads the whole file, too slow for a long one inside the open.
        var estimated = _format->duration_estimation_method == AVDurationEstimationMethod.AVFMT_DURATION_FROM_BITRATE;
        if (stream->duration != ffmpeg.AV_NOPTS_VALUE && stream->duration > 0)
            return (Ticks(stream->duration, stream->time_base.num, stream->time_base.den), estimated);
        if (_format->duration != ffmpeg.AV_NOPTS_VALUE && _format->duration > 0)
            return (Ticks(_format->duration, 1, ffmpeg.AV_TIME_BASE), estimated);
        return (TimeSpan.Zero, estimated);
    }

    /// <summary>
    /// The sum of the stream's packet durations, from a second, demux-only pass over its own format
    /// context (safe beside a decoder on another thread); null if any packet lacks one or it was cancelled.
    /// Cancelling ends it at the next read of the file, also while FFmpeg opens it.
    /// </summary>
    public static TimeSpan? PacketDuration(string path, int streamIndex, CancellationToken cancel)
    {
        var token = GCHandle.Alloc(cancel);
        var format = InterruptibleFormat(token);
        AVPacket* packet = null;
        try
        {
            if (cancel.IsCancellationRequested || ffmpeg.avformat_open_input(&format, path, null, null) < 0) return null;
            packet = ffmpeg.av_packet_alloc();
            if (ffmpeg.avformat_find_stream_info(format, null) < 0 || streamIndex >= format->nb_streams) return null;
            var timeBase = format->streams[streamIndex]->time_base;
            long total = 0;
            while (ffmpeg.av_read_frame(format, packet) >= 0)
            {
                if (cancel.IsCancellationRequested)
                {
                    ffmpeg.av_packet_unref(packet);
                    return null;
                }
                var duration = packet->duration;
                var ours = packet->stream_index == streamIndex;
                ffmpeg.av_packet_unref(packet);
                if (!ours) continue;
                if (duration <= 0) return null;
                total += duration;
            }
            return total > 0 && !cancel.IsCancellationRequested ? Ticks(total, timeBase.num, timeBase.den) : null;
        }
        finally
        {
            ffmpeg.av_packet_free(&packet);
            ffmpeg.avformat_close_input(&format);
            token.Free();
        }
    }

    /// <summary>A context to open a file with, whose reads end once the token behind <paramref name="cancel"/> is cancelled.</summary>
    private static AVFormatContext* InterruptibleFormat(GCHandle cancel)
    {
        var format = ffmpeg.avformat_alloc_context();
        format->interrupt_callback = new AVIOInterruptCB
        {
            callback = new AVIOInterruptCB_callback_func { Pointer = (nint)(delegate* unmanaged[Cdecl]<void*, int>)&IsCancelled },
            opaque = (void*)GCHandle.ToIntPtr(cancel),
        };
        return format;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int IsCancelled(void* token) =>
        ((CancellationToken)GCHandle.FromIntPtr((nint)token).Target!).IsCancellationRequested ? 1 : 0;

    /// <summary>Samples / rate from a Musepack SV8 stream header ("MPCK", then the "SH" packet); null if it cannot be read.</summary>
    internal static TimeSpan? Musepack8Duration(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            var head = new byte[Math.Min(file.Length, 4096)];
            file.ReadExactly(head);
            if (head.Length < 4 || !head.AsSpan(0, 4).SequenceEqual("MPCK"u8)) return null;
            var at = 4;
            long VarLen()
            {
                long value = 0;
                byte b;
                do
                {
                    b = head[at++];
                    value = value << 7 | (uint)(b & 0x7F);
                } while ((b & 0x80) != 0);
                return value;
            }
            while (at + 2 < head.Length)
            {
                var key = head.AsSpan(at, 2);
                var start = at;
                at += 2;
                var size = VarLen();
                if (key.SequenceEqual("SH"u8))
                {
                    at += 4 + 1; // CRC, stream version
                    var samples = VarLen();
                    VarLen(); // beginning silence
                    int[] rates = [44100, 48000, 37800, 32000];
                    var index = (head[at] >> 5) & 7;
                    return index < rates.Length && samples > 0 ? Ticks(samples, 1, rates[index]) : null;
                }
                if (size <= 0) return null;
                at = start + (int)size;
            }
        }
        catch (Exception ex) when (ex is IOException or IndexOutOfRangeException or ArgumentOutOfRangeException)
        {
        }
        return null;
    }

    private static TimeSpan Ticks(long value, int num, int den) =>
        new((long)((Int128)value * num * TimeSpan.TicksPerSecond / den));

    /// <summary>
    /// Sets up conversion to interleaved f32 at <paramref name="sampleRate"/> and <paramref name="channels"/>. Again for
    /// another output: then what was decoded is gone, and a <see cref="Seek"/> has to follow.
    /// </summary>
    public AudioOpenResult ConfigureOutput(int sampleRate, int channels)
    {
        FreeConversion();
        _outChannels = channels;
        AVChannelLayout inLayout = _codec->ch_layout;
        if (inLayout.order == AVChannelOrder.AV_CHANNEL_ORDER_UNSPEC) ffmpeg.av_channel_layout_default(&inLayout, inLayout.nb_channels);
        AVChannelLayout outLayout;
        ffmpeg.av_channel_layout_default(&outLayout, channels);

        SwrContext* swr = null;
        var r = ffmpeg.swr_alloc_set_opts2(&swr, &outLayout, AVSampleFormat.AV_SAMPLE_FMT_FLT, _codec->sample_rate,
                                           &inLayout, _codec->sample_fmt, _codec->sample_rate, 0, null);
        if (r >= 0 && inLayout.nb_channels == 1)
        {
            // Every channel gets the samples as they are; swresample itself would make them quieter, by a factor of 0.7071.
            var whole = stackalloc double[channels];
            new Span<double>(whole, channels).Fill(1);
            r = ffmpeg.swr_set_matrix(swr, whole, 1);
        }
        if (r >= 0) r = ffmpeg.swr_init(swr);
        var resampler = sampleRate == _codec->sample_rate ? "none" : KitaraFFmpeg.Describe().HasSoxr ? "soxr" : "swr";
        if (r >= 0 && resampler != "none") _resampler = Resampler.Create(_codec->sample_rate, sampleRate, channels, resampler == "soxr", out r);
        if (r < 0)
        {
            ffmpeg.swr_free(&swr);
            return AudioOpenResult.Failed(AudioError.UnsupportedFormat, ErrorText(r));
        }
        _swr = swr;
        (ResamplerName, OutputRate) = (resampler, sampleRate);
        return new AudioOpenResult(AudioError.None, Info, null);
    }

    /// <summary>
    /// How many samples before its target a seek starts to decode, where the codec isn't lossless: what such a decoder gives also
    /// depends on the frames before, in MP3 on several.
    /// </summary>
    private const int WarmUp = 8 * 1152;

    /// <summary>
    /// Moves to <paramref name="target"/>, sample-exact: seeks the demuxer to the seek point at or
    /// before it, then drops the decoded samples up to it. The next <see cref="Read"/> starts there.
    /// </summary>
    /// <exception cref="AudioDecodeException">The file could not be seeked.</exception>
    public void Seek(TimeSpan target)
    {
        FindFirstSample();
        var rate = _codec->sample_rate;
        var sample = (long)((Int128)Math.Max(0, target.Ticks) * rate / TimeSpan.TicksPerSecond);
        var descriptor = ffmpeg.avcodec_descriptor_get(_codec->codec_id);
        var from = descriptor != null && (descriptor->props & ffmpeg.AV_CODEC_PROP_LOSSY) == 0 ? sample : sample - WarmUp;

        // In Ogg only the end of a page has a time, so what FFmpeg says of the first page it comes to can be wrong. One is about a second long.
        if (IsFormat("ogg")) from -= 2 * rate;

        // Not each place is found, or can be read from, or says where it is: FLAC without a seek table fails near its end. From an earlier
        // place there is only more to drop. Before 0 is what an encoder put before the sound.
        _earlier.Clear();
        _earlier.Enqueue(from);
        if (from < 0) _earlier.Enqueue(0);
        if (sample >= rate) _earlier.Enqueue(sample - rate);
        _earlier.Enqueue(Math.Max(0, sample - (3 * rate)));
        _earlier.Enqueue(sample);
        _skipTo = sample;
        StartEarlier();
    }

    private bool IsFormat(string name) => Marshal.PtrToStringUTF8((nint)_format->iformat->name) == name;

    /// <summary>
    /// Decodes the first frame, where its time has to be seen: a WMA decoder gives nothing for the first packets, and unlike other files these
    /// don't say how much that is. The first frame that comes can have a time of 93 ms, but is what is heard first.
    /// </summary>
    private void FindFirstSample()
    {
        try
        {
            if (_firstSample is null && _framesDecoded == 0) ProduceFromHere();
        }
        catch (AudioDecodeException)
        {
            // It is damaged there. Another place may not be.
        }

        _firstSample ??= 0;
    }

    /// <summary>Goes to the next of the places to look for the target from.</summary>
    private void StartEarlier()
    {
        var r = -1;
        while (r < 0 && _earlier.TryDequeue(out var from)) r = SeekFile(from);
        if (r < 0) throw new AudioDecodeException(AudioError.CorruptFile, ErrorText(r));
        ffmpeg.avcodec_flush_buffers(_codec);
        if (_packetHeld)
        {
            ffmpeg.av_packet_unref(_packet); // from before the seek
            _packetHeld = false;
        }
        r = _resampler?.Reset() ?? 0;
        if (r < 0) throw new AudioDecodeException(AudioError.CorruptFile, ErrorText(r));
        _demuxEnded = _decoderEnded = _resamplerDrained = false;
        _pendingOffset = _pendingFrames = 0;
        _nextSample = -1;
        _unplaced = 0;
    }

    private int SeekFile(long sample)
    {
        var stream = _format->streams[_stream];
        var start = stream->start_time == ffmpeg.AV_NOPTS_VALUE ? 0 : stream->start_time;
        var tb = stream->time_base;
        var ts = start + (long)((Int128)(sample + _firstSample!.Value) * tb.den / ((long)tb.num * _codec->sample_rate));
        var result = ffmpeg.avformat_seek_file(_format, _stream, long.MinValue, ts, ts, 0);
        return result < 0 ? ffmpeg.av_seek_frame(_format, _stream, ts, ffmpeg.AVSEEK_FLAG_BACKWARD) : result;
    }

    /// <summary>Whether the target of the last seek is not reached yet, and can still be looked for from another place.</summary>
    private bool CanStartEarlier => _skipTo >= 0 && _earlier.Count > 0;

    /// <summary>The input sample (from the first decoded one) where <paramref name="frame"/> begins, or -1 if unknown.</summary>
    private long FrameStart(AVFrame* frame)
    {
        var pts = frame->best_effort_timestamp != ffmpeg.AV_NOPTS_VALUE ? frame->best_effort_timestamp : frame->pts;
        if (pts == ffmpeg.AV_NOPTS_VALUE) return _nextSample;
        var stream = _format->streams[_stream];
        var start = stream->start_time == ffmpeg.AV_NOPTS_VALUE ? 0 : stream->start_time;
        var tb = stream->time_base;
        var scaled = (Int128)(pts - start) * tb.num * _codec->sample_rate;
        var sample = (long)((scaled + tb.den / 2) / tb.den);
        sample -= _firstSample ??= sample;
        // A time that is only right to the millisecond leaves a hole after the frame before, or overlaps it, where there is neither.
        var coarseness = 2L * tb.num * _codec->sample_rate / tb.den;
        return _nextSample >= 0 && Math.Abs(sample - _nextSample) <= coarseness ? _nextSample : sample;
    }

    /// <summary>Converts a decoded frame, dropping the samples before a pending seek target. Returns frames produced.</summary>
    private int ConvertFrame(AVFrame* frame)
    {
        var frames = frame->nb_samples;
        var first = FrameStart(frame);
        if (first >= 0) _nextSample = first + frames;
        if (_skipTo < 0) return Convert(frame->extended_data, frames);

        if (CanStartEarlier)
        {
            if (first < 0 && (_unplaced += frames) < 2 * _codec->sample_rate) return 0; // until something says where this is
            if (first < 0 || first > _skipTo)
            {
                StartEarlier();
                return 0;
            }
        }

        // Unknown start: take the frame as starting at the target.
        var skip = first < 0 ? 0 : _skipTo - first;
        if (skip >= frames) return 0;
        _skipTo = -1;
        if (skip <= 0) return Convert(frame->extended_data, frames);

        var format = (AVSampleFormat)frame->format;
        var planar = ffmpeg.av_sample_fmt_is_planar(format) != 0;
        var channels = frame->ch_layout.nb_channels;
        var planes = planar ? channels : 1;
        var step = (long)ffmpeg.av_get_bytes_per_sample(format) * (planar ? 1 : channels) * skip;
        var input = stackalloc byte*[planes];
        for (var i = 0; i < planes; i++) input[i] = frame->extended_data[i] + step;
        return Convert(input, frames - (int)skip);
    }

    /// <summary>Fills <paramref name="destination"/> with interleaved frames.</summary>
    /// <returns>Frames written; 0 at the end of the file.</returns>
    /// <exception cref="AudioDecodeException">The file could not be decoded further.</exception>
    public int Read(Span<float> destination)
    {
        int want = destination.Length / _outChannels, got = 0;
        while (got < want)
        {
            if (_pendingFrames > 0)
            {
                var n = Math.Min(_pendingFrames, want - got);
                _pending.AsSpan(_pendingOffset * _outChannels, n * _outChannels).CopyTo(destination[(got * _outChannels)..]);
                _pendingOffset += n;
                _pendingFrames -= n;
                got += n;
                continue;
            }
            if (!Produce()) break;
        }
        return got;
    }

    /// <summary>Decodes and converts the next batch into the pending buffer; false at the end.</summary>
    private bool Produce()
    {
        while (true)
        {
            try
            {
                if (ProduceFromHere()) return true;
                if (!CanStartEarlier || _nextSample >= 0) return false; // the target is at the end, or after it
            }
            catch (AudioDecodeException) when (CanStartEarlier)
            {
                // The file has a place that it can't be read from; from an earlier one it may be.
            }

            StartEarlier();
        }
    }

    private bool ProduceFromHere()
    {
        var eagain = ffmpeg.AVERROR(ffmpeg.EAGAIN);
        while (true)
        {
            if (_decoderEnded)
            {
                // Every packet was damaged: the file is corrupt, not silent.
                if (_framesDecoded == 0 && _damagedPackets > 0)
                    throw new AudioDecodeException(AudioError.CorruptFile, _lastDamage ?? "No frame could be decoded.");
                if (_resamplerDrained) return false;
                _resamplerDrained = true;
                return _resampler is not null && SetPending(_resampler.Finish(ref _pending)) > 0;
            }

            var r = ffmpeg.avcodec_receive_frame(_codec, _frame);
            if (r == 0)
            {
                _framesDecoded += _frame->nb_samples;
                var n = ConvertFrame(_frame);
                ffmpeg.av_frame_unref(_frame);
                if (n > 0) return true;
                continue;
            }
            if (r == ffmpeg.AVERROR_EOF) { _decoderEnded = true; continue; }
            if (r != eagain) throw new AudioDecodeException(AudioError.CorruptFile, ErrorText(r));
            if (_packetHeld)
            {
                // The decoder refused this packet until its output was read; it now has been.
                _packetHeld = false;
                Send(eagain, afterDrain: true);
                continue;
            }
            if (_demuxEnded) { _decoderEnded = true; continue; }

            r = ffmpeg.av_read_frame(_format, _packet);
            if (r == ffmpeg.AVERROR_EOF)
            {
                _demuxEnded = true;
                ffmpeg.avcodec_send_packet(_codec, null);
                continue;
            }
            if (r < 0) throw new AudioDecodeException(AudioError.CorruptFile, ErrorText(r));
            if (_packet->stream_index == _stream) Send(eagain, afterDrain: false);
            else ffmpeg.av_packet_unref(_packet);
        }
    }

    /// <summary>
    /// Sends the read packet to the decoder. EAGAIN (output must be read first) keeps the packet to
    /// send again once the decoder's output is drained; a damaged packet is skipped, as players do;
    /// other failures end decoding.
    /// </summary>
    private void Send(int eagain, bool afterDrain)
    {
        var r = ffmpeg.avcodec_send_packet(_codec, _packet);
        if (r == eagain && !afterDrain)
        {
            _packetHeld = true;
            return;
        }
        ffmpeg.av_packet_unref(_packet);
        if (r == ffmpeg.AVERROR_INVALIDDATA)
        {
            _damagedPackets++;
            _lastDamage = ErrorText(r);
        }
        else if (r < 0) // including EAGAIN with the output drained, which FFmpeg's API rules out
            throw new AudioDecodeException(AudioError.CorruptFile, ErrorText(r));
    }

    private int Convert(byte** input, int inputFrames)
    {
        if (_resampler is null) return SetPending(ToFloat(input, inputFrames, ref _pending));
        var frames = ToFloat(input, inputFrames, ref _converted);
        return SetPending(frames < 0 ? frames : _resampler.Convert(_converted.AsSpan(0, frames * _outChannels), ref _pending));
    }

    private int ToFloat(byte** input, int inputFrames, ref float[] destination)
    {
        if (destination.Length < inputFrames * _outChannels) destination = new float[inputFrames * _outChannels];
        fixed (float* frames = destination)
        {
            var output = (byte*)frames;
            return ffmpeg.swr_convert(_swr, &output, inputFrames, input, inputFrames);
        }
    }

    private int SetPending(int frames)
    {
        if (frames < 0) throw new AudioDecodeException(AudioError.CorruptFile, ErrorText(frames));
        _pendingOffset = 0;
        return _pendingFrames = frames;
    }

    internal static string ErrorText(int error)
    {
        var buffer = stackalloc byte[256];
        ffmpeg.av_strerror(error, buffer, 256);
        return Marshal.PtrToStringUTF8((nint)buffer) ?? $"FFmpeg error {error}";
    }

    public void Dispose()
    {
        if (_format == null) return;
        Release();
        _interrupt.Free();
    }

    private void Release()
    {
        var frame = _frame; ffmpeg.av_frame_free(&frame); _frame = null;
        var packet = _packet; ffmpeg.av_packet_free(&packet); _packet = null;
        FreeConversion();
        var codec = _codec; ffmpeg.avcodec_free_context(&codec); _codec = null;
        var format = _format; ffmpeg.avformat_close_input(&format); _format = null;
    }

    private void FreeConversion()
    {
        var swr = _swr; ffmpeg.swr_free(&swr); _swr = null;
        _resampler?.Dispose();
        _resampler = null;
    }
}
