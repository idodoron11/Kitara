using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

namespace Kitara.Audio;

/// <summary>What the loaded FFmpeg offers Kitara.</summary>
/// <param name="Version">FFmpeg's version string; Kitara's own build reports "&lt;version&gt;-k&lt;n&gt;".</param>
/// <param name="AudioDecoders">Names of the audio decoders.</param>
/// <param name="OtherDecoders">Names of every decoder that is not an audio decoder (none in Kitara's build).</param>
/// <param name="HasSoxr">Whether swresample can resample with libsoxr.</param>
public sealed record FFmpegInfo(
    string Version,
    IReadOnlyList<string> AudioDecoders,
    IReadOnlyList<string> OtherDecoders,
    bool HasSoxr);

/// <summary>Kitara's own FFmpeg, loaded through FFmpeg.AutoGen from Kitara's folder, never from the system.</summary>
public static class KitaraFFmpeg
{
    private static readonly Lazy<FFmpegInfo> Info = new(Load);

    /// <summary>Loads FFmpeg (once) and describes it.</summary>
    public static FFmpegInfo Describe() => Info.Value;

    /// <summary>Loads FFmpeg from Kitara's folder if it is not loaded yet. Call before any other <c>ffmpeg.*</c> call.</summary>
    internal static void EnsureLoaded() => _ = Info.Value;

    private static unsafe FFmpegInfo Load()
    {
        // The libraries are copied next to the app (and each test assembly) at build time.
        ffmpeg.RootPath = AppContext.BaseDirectory;
        ffmpeg.av_log_set_level(ffmpeg.AV_LOG_ERROR);

        var audio = new List<string>();
        var other = new List<string>();
        void* opaque = null;
        AVCodec* codec;
        while ((codec = ffmpeg.av_codec_iterate(&opaque)) != null)
        {
            if (ffmpeg.av_codec_is_decoder(codec) == 0) continue;
            var name = Marshal.PtrToStringUTF8((nint)codec->name) ?? "";
            (codec->type == AVMediaType.AVMEDIA_TYPE_AUDIO ? audio : other).Add(name);
        }

        return new FFmpegInfo(ffmpeg.av_version_info(), audio, other, ProbeSoxr());
    }

    // av_opt_set("resampler", "soxr") succeeds even without libsoxr; only swr_init fails
    // (Audio engine spike), so the probe initialises a real context.
    private static unsafe bool ProbeSoxr()
    {
        AVChannelLayout stereo;
        ffmpeg.av_channel_layout_default(&stereo, 2);
        SwrContext* swr = null;
        try
        {
            return ffmpeg.swr_alloc_set_opts2(&swr,
                       &stereo, AVSampleFormat.AV_SAMPLE_FMT_FLT, 48000,
                       &stereo, AVSampleFormat.AV_SAMPLE_FMT_FLT, 44100, 0, null) >= 0
                   && ffmpeg.av_opt_set(swr, "resampler", "soxr", 0) >= 0
                   && ffmpeg.swr_init(swr) >= 0;
        }
        finally
        {
            ffmpeg.swr_free(&swr);
        }
    }
}
