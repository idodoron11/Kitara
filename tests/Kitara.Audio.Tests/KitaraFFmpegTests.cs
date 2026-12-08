using System.Reflection;

namespace Kitara.Audio.Tests;

public sealed class KitaraFFmpegTests
{
    // Milestone 01's PB-01 formats (external/ffmpeg/build.sh, release k2) and libsoxr.
    public static TheoryData<string> ListedDecoders => new()
    {
        "flac", "vorbis", "opus", "aac", "alac", "mp1float", "mp2float", "mp3float", "speex",
        "wavpack", "tak", "mpc7", "mpc8", "ape", "tta", "ac3", "eac3", "adpcm_adx",
        "wmav1", "wmav2", "wmapro", "wmalossless",
        "pcm_s16le", "pcm_s24le", "pcm_s32le", "pcm_f32le",
        "pcm_s16be", "pcm_s24be", "pcm_s32be", "pcm_f32be",
    };

    private static string PinnedTag() =>
        typeof(KitaraFFmpegTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a => a.Key == "KitaraFFmpegTag").Value!;

    [Fact]
    public void Loads_the_pinned_build_from_Kitaras_own_folder()
    {
        var info = KitaraFFmpeg.Describe();

        // "ffmpeg-9.1-k1" -> "9.1-k1": only Kitara's build carries the -k<n> suffix.
        Assert.Equal(PinnedTag()["ffmpeg-".Length..], info.Version);
    }

    [Theory]
    [MemberData(nameof(ListedDecoders))]
    public void Has_each_listed_decoder(string decoder) =>
        Assert.Contains(decoder, KitaraFFmpeg.Describe().AudioDecoders);

    [Fact]
    public void Has_only_audio_decoders() =>
        Assert.Empty(KitaraFFmpeg.Describe().OtherDecoders);

    [Fact]
    public void Resamples_with_libsoxr() =>
        Assert.True(KitaraFFmpeg.Describe().HasSoxr);
}
