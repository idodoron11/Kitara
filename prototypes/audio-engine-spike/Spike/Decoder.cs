// PROTOTYPE (audio engine spike) - throwaway, never merged.
// FFmpeg decode -> swresample to interleaved float stereo at the *output* rate.
// Gapless trimming (encoder delay / padding) is left to FFmpeg's defaults.
using FFmpeg.AutoGen;

namespace Spike;

public sealed unsafe class Decoder : IDisposable
{
    public const int Channels = 2;
    AVFormatContext* _fmt;
    AVCodecContext* _cc;
    SwrContext* _swr;
    AVPacket* _pkt;
    AVFrame* _frame;
    readonly int _stream;
    bool _demuxEof, _decoderEof, _swrDone;
    float[] _pending = new float[8192 * Channels];
    int _pendingOff, _pendingFrames;

    public string Path { get; }
    public string Codec { get; }
    public int SourceRate { get; }
    public int SourceChannels { get; }
    public string SourceFormat { get; }
    public int OutRate { get; }
    public string Resampler { get; } = "none";
    public long FramesOut { get; private set; }

    public Decoder(string path, int outRate)
    {
        Path = path;
        AVFormatContext* fmt = null;
        Check(ffmpeg.avformat_open_input(&fmt, path, null, null), "open");
        _fmt = fmt;
        Check(ffmpeg.avformat_find_stream_info(_fmt, null), "stream info");
        AVCodec* codec = null;
        _stream = Check(ffmpeg.av_find_best_stream(_fmt, AVMediaType.AVMEDIA_TYPE_AUDIO, -1, -1, &codec, 0), "audio stream");
        _cc = ffmpeg.avcodec_alloc_context3(codec);
        Check(ffmpeg.avcodec_parameters_to_context(_cc, _fmt->streams[_stream]->codecpar), "params");
        Check(ffmpeg.avcodec_open2(_cc, codec, null), "codec open");
        for (int i = 0; i < _fmt->nb_streams; i++) if (i != _stream) _fmt->streams[i]->discard = AVDiscard.AVDISCARD_ALL;

        Codec = ffmpeg.avcodec_get_name(_cc->codec_id);
        SourceRate = _cc->sample_rate;
        SourceChannels = _cc->ch_layout.nb_channels;
        SourceFormat = ffmpeg.av_get_sample_fmt_name(_cc->sample_fmt) + (_cc->bits_per_raw_sample > 0 ? $"/{_cc->bits_per_raw_sample}bit" : "");
        OutRate = outRate;

        AVChannelLayout inLayout = _cc->ch_layout;
        if (inLayout.order == AVChannelOrder.AV_CHANNEL_ORDER_UNSPEC) ffmpeg.av_channel_layout_default(&inLayout, inLayout.nb_channels);
        AVChannelLayout outLayout;
        ffmpeg.av_channel_layout_default(&outLayout, Channels);
        SwrContext* swr = null;
        Check(ffmpeg.swr_alloc_set_opts2(&swr, &outLayout, AVSampleFormat.AV_SAMPLE_FMT_FLT, outRate,
                                         &inLayout, _cc->sample_fmt, SourceRate, 0, null), "swr alloc");
        _swr = swr;
        if (SourceRate != outRate)
        {
            Resampler = ffmpeg.av_opt_set(_swr, "resampler", "soxr", 0) >= 0 ? "soxr" : "swr";
            if (Resampler == "soxr") ffmpeg.av_opt_set_int(_swr, "precision", 28, 0);
        }
        if (ffmpeg.swr_init(_swr) < 0 && Resampler == "soxr")
        {
            // FFmpeg built without libsoxr (e.g. Homebrew): av_opt_set accepted the name but init fails. Rebuild with the built-in swr resampler.
            ffmpeg.swr_free(&swr);
            Check(ffmpeg.swr_alloc_set_opts2(&swr, &outLayout, AVSampleFormat.AV_SAMPLE_FMT_FLT, outRate,
                                             &inLayout, _cc->sample_fmt, SourceRate, 0, null), "swr alloc");
            _swr = swr;
            Resampler = "swr";
            Check(ffmpeg.swr_init(_swr), "swr init");
        }
        else Check(ffmpeg.swr_init(_swr), "swr init");
        _pkt = ffmpeg.av_packet_alloc();
        _frame = ffmpeg.av_frame_alloc();
    }

    /// <summary>Fills dst (interleaved stereo float). Returns frames written; 0 = end of track.</summary>
    public int Read(Span<float> dst)
    {
        int want = dst.Length / Channels, got = 0;
        while (got < want)
        {
            if (_pendingFrames > 0)
            {
                int n = Math.Min(_pendingFrames, want - got);
                _pending.AsSpan(_pendingOff * Channels, n * Channels).CopyTo(dst.Slice(got * Channels));
                _pendingOff += n; _pendingFrames -= n; got += n;
                continue;
            }
            if (!Produce()) break;
        }
        FramesOut += got;
        return got;
    }

    // AVERROR(EAGAIN): errno EAGAIN is 11 on Linux/Windows but 35 on macOS
    static readonly int AvErrorEagain = OperatingSystem.IsMacOS() ? -35 : -11;

    bool Produce()
    {
        while (true)
        {
            if (_decoderEof)
            {
                if (_swrDone) return false;
                int n = Convert(null, 0);   // drain the resampler's delay line
                if (n <= 0) { _swrDone = true; return false; }
                return true;
            }
            int r = ffmpeg.avcodec_receive_frame(_cc, _frame);
            if (r == 0)
            {
                int n = Convert(_frame->extended_data, _frame->nb_samples);
                ffmpeg.av_frame_unref(_frame);
                if (n > 0) return true;
                continue;
            }
            if (r == ffmpeg.AVERROR_EOF) { _decoderEof = true; continue; }
            if (r != AvErrorEagain) Check(r, "receive");
            if (_demuxEof) { _decoderEof = true; continue; }

            r = ffmpeg.av_read_frame(_fmt, _pkt);
            if (r < 0) { _demuxEof = true; ffmpeg.avcodec_send_packet(_cc, null); continue; }
            if (_pkt->stream_index == _stream) ffmpeg.avcodec_send_packet(_cc, _pkt);
            ffmpeg.av_packet_unref(_pkt);
        }
    }

    int Convert(byte** input, int inSamples)
    {
        int cap = ffmpeg.swr_get_out_samples(_swr, inSamples) + 64;
        if (_pending.Length < cap * Channels) _pending = new float[cap * Channels];
        fixed (float* p = _pending)
        {
            byte* outp = (byte*)p;
            int n = ffmpeg.swr_convert(_swr, &outp, cap, input, inSamples);
            if (n < 0) Check(n, "swr_convert");
            _pendingOff = 0; _pendingFrames = n;
            return n;
        }
    }

    static int Check(int r, string what)
    {
        if (r < 0)
        {
            var buf = stackalloc byte[256];
            ffmpeg.av_strerror(r, buf, 256);
            throw new InvalidOperationException($"FFmpeg {what}: {new string((sbyte*)buf)}");
        }
        return r;
    }

    public void Dispose()
    {
        var f = _frame; ffmpeg.av_frame_free(&f);
        var p = _pkt; ffmpeg.av_packet_free(&p);
        var s = _swr; ffmpeg.swr_free(&s);
        var c = _cc; ffmpeg.avcodec_free_context(&c);
        var fm = _fmt; ffmpeg.avformat_close_input(&fm);
        _fmt = null;
    }
}
