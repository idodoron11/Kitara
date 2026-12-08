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
/// the output's rate and channel count (soxr when FFmpeg has it, else swr). Encoder delay and
/// padding are trimmed by FFmpeg's defaults. Not thread-safe: one thread uses it at a time.
/// </summary>
internal sealed unsafe class FFmpegDecoder : IDisposable
{
    private AVFormatContext* _format;
    private AVCodecContext* _codec;
    private SwrContext* _swr;
    private AVPacket* _packet;
    private AVFrame* _frame;
    private readonly int _stream;
    private int _outChannels;
    private bool _demuxEnded, _decoderEnded, _resamplerDrained;
    private float[] _pending = new float[8192 * 2];
    private int _pendingOffset, _pendingFrames;
    private long _skipTo = -1;      // after a seek: the first input sample to keep, until reached
    private long _nextSample = -1;  // where the next decoded frame starts when it carries no timestamp

    private FFmpegDecoder(AVFormatContext* format, int stream)
    {
        _format = format;
        _stream = stream;
    }

    public AudioFileInfo Info { get; private set; } = null!;

    /// <summary>"soxr", "swr", or "none" while the rates match.</summary>
    public string Resampler { get; private set; } = "none";

    /// <summary>Opens the file and its decoder. The result says why when it cannot.</summary>
    public static AudioOpenResult Open(string path, out FFmpegDecoder? decoder)
    {
        decoder = null;
        KitaraFFmpeg.EnsureLoaded();
        if (!File.Exists(path)) return AudioOpenResult.Failed(AudioError.UnreadableFile, "The file does not exist.");

        AVFormatContext* format = null;
        var r = ffmpeg.avformat_open_input(&format, path, null, null);
        if (r < 0)
            return AudioOpenResult.Failed(r == ffmpeg.AVERROR_INVALIDDATA ? AudioError.UnsupportedFormat : AudioError.UnreadableFile, ErrorText(r));

        r = ffmpeg.avformat_find_stream_info(format, null);
        if (r < 0)
        {
            ffmpeg.avformat_close_input(&format);
            return AudioOpenResult.Failed(AudioError.CorruptFile, ErrorText(r));
        }

        AVCodec* codec = null;
        var stream = ffmpeg.av_find_best_stream(format, AVMediaType.AVMEDIA_TYPE_AUDIO, -1, -1, &codec, 0);
        if (stream < 0 || codec == null)
        {
            ffmpeg.avformat_close_input(&format);
            return AudioOpenResult.Failed(AudioError.UnsupportedFormat, stream < 0 ? ErrorText(stream) : "No decoder for the audio stream.");
        }

        var created = new FFmpegDecoder(format, stream);
        var result = created.OpenCodec(path, codec);
        if (!result.Succeeded)
        {
            created.Dispose();
            return result;
        }
        decoder = created;
        return result;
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

        Info = new AudioFileInfo(
            path,
            ffmpeg.avcodec_get_name(_codec->codec_id),
            _codec->sample_rate,
            _codec->ch_layout.nb_channels,
            Duration(avStream));
        _packet = ffmpeg.av_packet_alloc();
        _frame = ffmpeg.av_frame_alloc();
        return new AudioOpenResult(AudioError.None, Info, null);
    }

    private TimeSpan Duration(AVStream* stream)
    {
        if (stream->duration != ffmpeg.AV_NOPTS_VALUE && stream->duration > 0)
            return Ticks(stream->duration, stream->time_base.num, stream->time_base.den);
        if (_format->duration != ffmpeg.AV_NOPTS_VALUE && _format->duration > 0)
            return Ticks(_format->duration, 1, ffmpeg.AV_TIME_BASE);
        return TimeSpan.Zero;
    }

    private static TimeSpan Ticks(long value, int num, int den) =>
        new((long)((Int128)value * num * TimeSpan.TicksPerSecond / den));

    /// <summary>Sets up conversion to interleaved f32 at <paramref name="sampleRate"/> and <paramref name="channels"/>.</summary>
    public AudioOpenResult ConfigureOutput(int sampleRate, int channels)
    {
        _outChannels = channels;
        AVChannelLayout inLayout = _codec->ch_layout;
        if (inLayout.order == AVChannelOrder.AV_CHANNEL_ORDER_UNSPEC) ffmpeg.av_channel_layout_default(&inLayout, inLayout.nb_channels);
        AVChannelLayout outLayout;
        ffmpeg.av_channel_layout_default(&outLayout, channels);

        var resampler = sampleRate == _codec->sample_rate ? "none" : KitaraFFmpeg.Describe().HasSoxr ? "soxr" : "swr";
        SwrContext* swr = null;
        var r = ffmpeg.swr_alloc_set_opts2(&swr, &outLayout, AVSampleFormat.AV_SAMPLE_FMT_FLT, sampleRate,
                                           &inLayout, _codec->sample_fmt, _codec->sample_rate, 0, null);
        if (r >= 0 && resampler == "soxr")
        {
            // Probed at load time (KitaraFFmpeg.Describe): av_opt_set alone accepts "soxr" even without libsoxr.
            r = ffmpeg.av_opt_set(swr, "resampler", "soxr", 0);
            if (r >= 0) r = ffmpeg.av_opt_set_int(swr, "precision", 28, 0);
        }
        if (r >= 0) r = ffmpeg.swr_init(swr);
        if (r < 0)
        {
            ffmpeg.swr_free(&swr);
            return AudioOpenResult.Failed(AudioError.UnsupportedFormat, ErrorText(r));
        }
        _swr = swr;
        Resampler = resampler;
        return new AudioOpenResult(AudioError.None, Info, null);
    }

    /// <summary>
    /// Moves to <paramref name="target"/>, sample-exact: seeks the demuxer to the seek point at or
    /// before it, then drops the decoded samples up to it. The next <see cref="Read"/> starts there.
    /// </summary>
    /// <exception cref="AudioDecodeException">The file could not be seeked.</exception>
    public void Seek(TimeSpan target)
    {
        var stream = _format->streams[_stream];
        var rate = _codec->sample_rate;
        var sample = (long)((Int128)Math.Max(0, target.Ticks) * rate / TimeSpan.TicksPerSecond);
        var start = stream->start_time == ffmpeg.AV_NOPTS_VALUE ? 0 : stream->start_time;
        var tb = stream->time_base;
        var ts = start + (long)((Int128)sample * tb.den / ((long)tb.num * rate));

        var r = ffmpeg.avformat_seek_file(_format, _stream, long.MinValue, ts, ts, 0);
        if (r < 0) r = ffmpeg.av_seek_frame(_format, _stream, ts, ffmpeg.AVSEEK_FLAG_BACKWARD);
        if (r < 0) throw new AudioDecodeException(AudioError.CorruptFile, ErrorText(r));
        ffmpeg.avcodec_flush_buffers(_codec);
        r = ffmpeg.swr_init(_swr); // re-initialising empties the resampler's delay line
        if (r < 0) throw new AudioDecodeException(AudioError.CorruptFile, ErrorText(r));
        _demuxEnded = _decoderEnded = _resamplerDrained = false;
        _pendingOffset = _pendingFrames = 0;
        _skipTo = sample;
        _nextSample = -1;
    }

    /// <summary>The input sample (from the stream's start) where <paramref name="frame"/> begins, or -1 if unknown.</summary>
    private long FrameStart(AVFrame* frame)
    {
        var pts = frame->best_effort_timestamp != ffmpeg.AV_NOPTS_VALUE ? frame->best_effort_timestamp : frame->pts;
        if (pts == ffmpeg.AV_NOPTS_VALUE) return _nextSample;
        var stream = _format->streams[_stream];
        var start = stream->start_time == ffmpeg.AV_NOPTS_VALUE ? 0 : stream->start_time;
        var tb = stream->time_base;
        var scaled = (Int128)(pts - start) * tb.num * _codec->sample_rate;
        return (long)((scaled + tb.den / 2) / tb.den);
    }

    /// <summary>Converts a decoded frame, dropping the samples before a pending seek target. Returns frames produced.</summary>
    private int ConvertFrame(AVFrame* frame)
    {
        var frames = frame->nb_samples;
        var first = FrameStart(frame);
        if (first >= 0) _nextSample = first + frames;
        if (_skipTo < 0) return Convert(frame->extended_data, frames);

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
        var eagain = ffmpeg.AVERROR(ffmpeg.EAGAIN);
        while (true)
        {
            if (_decoderEnded)
            {
                if (_resamplerDrained) return false;
                if (Convert(null, 0) > 0) return true; // the resampler's delay line
                _resamplerDrained = true;
                return false;
            }

            var r = ffmpeg.avcodec_receive_frame(_codec, _frame);
            if (r == 0)
            {
                var n = ConvertFrame(_frame);
                ffmpeg.av_frame_unref(_frame);
                if (n > 0) return true;
                continue;
            }
            if (r == ffmpeg.AVERROR_EOF) { _decoderEnded = true; continue; }
            if (r != eagain) throw new AudioDecodeException(AudioError.CorruptFile, ErrorText(r));
            if (_demuxEnded) { _decoderEnded = true; continue; }

            r = ffmpeg.av_read_frame(_format, _packet);
            if (r == ffmpeg.AVERROR_EOF)
            {
                _demuxEnded = true;
                ffmpeg.avcodec_send_packet(_codec, null);
                continue;
            }
            if (r < 0) throw new AudioDecodeException(AudioError.CorruptFile, ErrorText(r));
            if (_packet->stream_index == _stream)
            {
                r = ffmpeg.avcodec_send_packet(_codec, _packet);
                // A damaged packet is skipped, as players do; other failures end decoding.
                if (r < 0 && r != ffmpeg.AVERROR_INVALIDDATA && r != eagain)
                {
                    ffmpeg.av_packet_unref(_packet);
                    throw new AudioDecodeException(AudioError.CorruptFile, ErrorText(r));
                }
            }
            ffmpeg.av_packet_unref(_packet);
        }
    }

    private int Convert(byte** input, int inputFrames)
    {
        var capacity = ffmpeg.swr_get_out_samples(_swr, inputFrames) + 64;
        if (_pending.Length < capacity * _outChannels) _pending = new float[capacity * _outChannels];
        fixed (float* pending = _pending)
        {
            var output = (byte*)pending;
            var n = ffmpeg.swr_convert(_swr, &output, capacity, input, inputFrames);
            if (n < 0) throw new AudioDecodeException(AudioError.CorruptFile, ErrorText(n));
            _pendingOffset = 0;
            _pendingFrames = n;
            return n;
        }
    }

    internal static string ErrorText(int error)
    {
        var buffer = stackalloc byte[256];
        ffmpeg.av_strerror(error, buffer, 256);
        return Marshal.PtrToStringUTF8((nint)buffer) ?? $"FFmpeg error {error}";
    }

    public void Dispose()
    {
        var frame = _frame; ffmpeg.av_frame_free(&frame); _frame = null;
        var packet = _packet; ffmpeg.av_packet_free(&packet); _packet = null;
        var swr = _swr; ffmpeg.swr_free(&swr); _swr = null;
        var codec = _codec; ffmpeg.avcodec_free_context(&codec); _codec = null;
        var format = _format; ffmpeg.avformat_close_input(&format); _format = null;
    }
}
