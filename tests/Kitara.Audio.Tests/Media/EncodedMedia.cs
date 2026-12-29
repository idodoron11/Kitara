using FFmpeg.AutoGen;

namespace Kitara.Audio.Tests;

/// <summary>
/// Test media encoded during the run with Kitara's own FFmpeg (its native encoders and muxers,
/// release k2 on): a stereo tone (440 Hz left, 660 Hz right) of an exact number of frames, so the
/// reference length is known. Test-only; the product never encodes yet.
/// </summary>
public static unsafe class EncodedMedia
{
    /// <summary>Encodes <paramref name="frames"/> frames of the tone with <paramref name="encoder"/> into a <paramref name="muxer"/> file.</summary>
    /// <param name="muxerOptions">Muxer options, for example <c>write_bext=1</c> for a BWF.</param>
    /// <param name="sweep">A rising sweep (not periodic, so positions in it are unambiguous) instead of the tone.</param>
    /// <param name="first">Which frame of the endless tone the file starts with.</param>
    public static string Write(string path, string muxer, string encoder, int sampleRate, int frames,
                               long bitRate = 0, bool sweep = false, long first = 0, params (string Key, string Value)[] muxerOptions)
    {
        KitaraFFmpeg.Describe(); // loads Kitara's FFmpeg from the test's folder

        AVFormatContext* format = null;
        Check(ffmpeg.avformat_alloc_output_context2(&format, null, muxer, path), "alloc muxer " + muxer);
        AVCodecContext* codec = null;
        SwrContext* swr = null;
        AVFrame* frame = null;
        AVPacket* packet = null;
        try
        {
            var avCodec = ffmpeg.avcodec_find_encoder_by_name(encoder);
            if (avCodec == null) throw new InvalidOperationException($"Kitara's FFmpeg has no {encoder} encoder.");
            var stream = ffmpeg.avformat_new_stream(format, null);
            codec = ffmpeg.avcodec_alloc_context3(avCodec);
            codec->sample_rate = sampleRate;
            ffmpeg.av_channel_layout_default(&codec->ch_layout, 2);
            codec->sample_fmt = FirstSampleFormat(codec, avCodec);
            codec->time_base = new AVRational { num = 1, den = sampleRate };
            if (bitRate > 0) codec->bit_rate = bitRate;
            codec->strict_std_compliance = ffmpeg.FF_COMPLIANCE_EXPERIMENTAL; // opus, vorbis
            if ((format->oformat->flags & ffmpeg.AVFMT_GLOBALHEADER) != 0) codec->flags |= ffmpeg.AV_CODEC_FLAG_GLOBAL_HEADER;
            Check(ffmpeg.avcodec_open2(codec, avCodec, null), "open encoder " + encoder);
            Check(ffmpeg.avcodec_parameters_from_context(stream->codecpar, codec), "codec parameters");
            stream->time_base = codec->time_base;

            if ((format->oformat->flags & ffmpeg.AVFMT_NOFILE) == 0)
                Check(ffmpeg.avio_open(&format->pb, path, ffmpeg.AVIO_FLAG_WRITE), "create " + path);
            AVDictionary* options = null;
            foreach (var (key, value) in muxerOptions) ffmpeg.av_dict_set(&options, key, value, 0);
            var r = ffmpeg.avformat_write_header(format, &options);
            ffmpeg.av_dict_free(&options);
            Check(r, "write header");

            AVChannelLayout stereo;
            ffmpeg.av_channel_layout_default(&stereo, 2);
            Check(ffmpeg.swr_alloc_set_opts2(&swr, &codec->ch_layout, codec->sample_fmt, sampleRate,
                                             &stereo, AVSampleFormat.AV_SAMPLE_FMT_FLT, sampleRate, 0, null), "swr");
            Check(ffmpeg.swr_init(swr), "swr init");

            var variable = (avCodec->capabilities & ffmpeg.AV_CODEC_CAP_VARIABLE_FRAME_SIZE) != 0;
            var frameSize = codec->frame_size > 0 && !variable ? codec->frame_size : 1024;
            var smallLast = variable || codec->frame_size == 0 || (avCodec->capabilities & ffmpeg.AV_CODEC_CAP_SMALL_LAST_FRAME) != 0;
            frame = ffmpeg.av_frame_alloc();
            packet = ffmpeg.av_packet_alloc();
            var tone = new float[frameSize * 2];
            for (long start = 0; start < frames; start += frameSize)
            {
                var n = (int)Math.Min(frameSize, frames - start);
                var size = smallLast ? n : frameSize; // the encoder's last frame is padded with silence
                Array.Clear(tone);
                if (sweep) Sweep(tone, start, n, sampleRate, frames);
                else Tone(tone, first + start, n, sampleRate);
                ffmpeg.av_frame_unref(frame);
                frame->nb_samples = size;
                frame->format = (int)codec->sample_fmt;
                frame->sample_rate = sampleRate;
                Check(ffmpeg.av_channel_layout_copy(&frame->ch_layout, &codec->ch_layout), "layout");
                Check(ffmpeg.av_frame_get_buffer(frame, 0), "frame buffer");
                fixed (float* input = tone)
                {
                    var interleaved = (byte*)input;
                    Check(ffmpeg.swr_convert(swr, frame->extended_data, size, &interleaved, size), "convert");
                }
                frame->pts = start;
                Check(ffmpeg.avcodec_send_frame(codec, frame), "encode");
                WritePackets(format, codec, stream, packet);
            }
            Check(ffmpeg.avcodec_send_frame(codec, null), "flush encoder");
            WritePackets(format, codec, stream, packet);
            Check(ffmpeg.av_write_trailer(format), "write trailer");
        }
        finally
        {
            ffmpeg.av_packet_free(&packet);
            ffmpeg.av_frame_free(&frame);
            ffmpeg.swr_free(&swr);
            ffmpeg.avcodec_free_context(&codec);
            if (format != null && (format->oformat->flags & ffmpeg.AVFMT_NOFILE) == 0) ffmpeg.avio_closep(&format->pb);
            ffmpeg.avformat_free_context(format);
        }
        return path;
    }

    /// <summary>The tone's interleaved stereo samples for frames [start, start + count).</summary>
    public static void Tone(Span<float> destination, long start, int count, int sampleRate, double amplitude = 0.4)
    {
        for (var i = 0; i < count; i++)
        {
            var t = (double)(start + i) / sampleRate;
            destination[i * 2] = (float)(amplitude * Math.Sin(2 * Math.PI * 440 * t));
            destination[i * 2 + 1] = (float)(amplitude * Math.Sin(2 * Math.PI * 660 * t));
        }
    }

    /// <summary>A sine sweeping from 200 Hz to 2 kHz over <paramref name="total"/> frames, both channels (right inverted).</summary>
    public static void Sweep(Span<float> destination, long start, int count, int sampleRate, long total, double amplitude = 0.4)
    {
        double f0 = 200, f1 = 2000, length = (double)total / sampleRate;
        for (var i = 0; i < count; i++)
        {
            var t = (double)(start + i) / sampleRate;
            var phase = 2 * Math.PI * (f0 * t + (f1 - f0) * t * t / (2 * length));
            destination[i * 2] = (float)(amplitude * Math.Sin(phase));
            destination[i * 2 + 1] = -destination[i * 2];
        }
    }

    private static void WritePackets(AVFormatContext* format, AVCodecContext* codec, AVStream* stream, AVPacket* packet)
    {
        while (true)
        {
            var r = ffmpeg.avcodec_receive_packet(codec, packet);
            if (r == ffmpeg.AVERROR(ffmpeg.EAGAIN) || r == ffmpeg.AVERROR_EOF) return;
            Check(r, "receive packet");
            ffmpeg.av_packet_rescale_ts(packet, codec->time_base, stream->time_base);
            packet->stream_index = stream->index;
            Check(ffmpeg.av_interleaved_write_frame(format, packet), "write packet");
        }
    }

    private static AVSampleFormat FirstSampleFormat(AVCodecContext* context, AVCodec* codec)
    {
        void* formats = null;
        var count = 0;
        Check(ffmpeg.avcodec_get_supported_config(context, codec, AVCodecConfig.AV_CODEC_CONFIG_SAMPLE_FORMAT, 0, &formats, &count), "sample formats");
        if (formats == null || count == 0) return AVSampleFormat.AV_SAMPLE_FMT_FLTP;
        return ((AVSampleFormat*)formats)[0];
    }

    private static void Check(int result, string what)
    {
        if (result >= 0) return;
        var buffer = stackalloc byte[256];
        ffmpeg.av_strerror(result, buffer, 256);
        throw new InvalidOperationException($"{what}: {System.Runtime.InteropServices.Marshal.PtrToStringUTF8((nint)buffer)}");
    }
}
