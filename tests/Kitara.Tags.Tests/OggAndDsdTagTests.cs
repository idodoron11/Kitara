using Kitara.Audio.Tests;
using Kitara.Fields;
using TagLib;

namespace Kitara.Tags.Tests;

/// <summary>
/// The formats TagLib# lacks, read through the fork's added classes: Speex and Ogg FLAC
/// (Vorbis comments), DSF and DSDIFF (ID3v2, DIIN), and <c>.dsd</c> files of either kind.
/// </summary>
public sealed class OggAndDsdTagTests : IDisposable
{
    private static readonly TestTags Tags = new("DSD Title", "DSD Artist", "DSD Album", Year: 2016, TrackNo: 3);

    private readonly string _folder = TestMedia.TempFolder();
    private readonly ITagReader _reader = new TagReader();

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData("song.spx")] // the committed speexenc tone
    [InlineData("song.oga")] // Ogg FLAC from Kitara's FFmpeg
    public void An_ogg_codec_taglib_lacks_gives_its_vorbis_comment(string name)
    {
        var path = TaggedMedia.Edit(TaggedMedia.Tone(_folder, name), file =>
        {
            var xiph = file.Tag<TagLib.Ogg.XiphComment>(TagTypes.Xiph);
            xiph.SetField("TITLE", "Ogg Title");
            xiph.SetField("ARTIST", "First", "Second");
            xiph.SetField("ALBUM", "Ogg Album");
            xiph.SetField("TRACKNUMBER", "4");
        });

        var result = _reader.Read(path);

        Assert.Equal(TagReadOutcome.Read, result.Outcome);
        Assert.True(result.Blocks.HasFlag(TagBlocks.Xiph));
        Assert.Equal("Ogg Title", result.Fields[FieldCode.Title].Text);
        Assert.Equal(["First", "Second"], result.Fields.GetList(FieldCode.Artist).Select(v => v.Text));
        Assert.Equal("Ogg Album", result.Fields[FieldCode.Album].Text);
        Assert.Equal(4, result.Fields[FieldCode.TrackNo].Number);
        Assert.NotNull(result.Properties);
        Assert.InRange(result.Properties!.Duration.TotalSeconds, TaggedMedia.Seconds - 0.1, TaggedMedia.Seconds + 0.1);
    }

    [Fact]
    public void An_ogg_flac_file_from_ffmpeg_reads_without_tags_added()
    {
        var result = _reader.Read(TaggedMedia.Tone(_folder, "plain.oga"));

        Assert.Equal(TagReadOutcome.Read, result.Outcome);
        Assert.Equal(44100, result.Properties!.SampleRate);
        Assert.Equal(16, result.Properties.BitDepth);
    }

    [Theory]
    [InlineData("song.dsf")]
    [InlineData("song.dsd")]
    public void A_dsf_file_gives_its_id3v2_tag(string name)
    {
        var path = TaggedMedia.Edit(DsdMedia.Dsf(_folder, name), file =>
        {
            var tag = file.Tag<TagLib.Id3v2.Tag>(TagTypes.Id3v2);
            tag.Title = Tags.Title;
            tag.Performers = [Tags.Artist!];
            tag.Album = Tags.Album;
        });

        var result = _reader.Read(path);

        Assert.Equal(TagReadOutcome.Read, result.Outcome);
        Assert.True(result.Blocks.HasFlag(TagBlocks.Id3v2));
        Assert.Equal(Tags.Title, result.Fields[FieldCode.Title].Text);
        Assert.Equal(Tags.Artist, result.Fields[FieldCode.Artist].Text);
        Assert.Equal(Tags.Album, result.Fields[FieldCode.Album].Text);
        Assert.Equal(DsdMedia.SampleRate, result.Properties!.SampleRate);
    }

    [Theory]
    [InlineData("root.dff", DsdMedia.Id3Place.Root)]
    [InlineData("prop.dff", DsdMedia.Id3Place.Prop)]
    [InlineData("root.dsd", DsdMedia.Id3Place.Root)]
    [InlineData("prop.dsd", DsdMedia.Id3Place.Prop)]
    public void A_dsdiff_file_gives_its_id3_chunk_over_diin(string name, DsdMedia.Id3Place place)
    {
        var path = DsdMedia.Dsdiff(_folder, name, Tags, place, diinTitle: "DIIN Title", diinArtist: "DIIN Artist");

        var result = _reader.Read(path);

        Assert.Equal(TagReadOutcome.Read, result.Outcome);
        Assert.True(result.Blocks.HasFlag(TagBlocks.Id3v2));
        Assert.True(result.Blocks.HasFlag(TagBlocks.Diin));
        Assert.Equal(Tags.Title, result.Fields[FieldCode.Title].Text);
        Assert.Equal(Tags.Artist, result.Fields[FieldCode.Artist].Text);
        Assert.Equal(Tags.Album, result.Fields[FieldCode.Album].Text);
        Assert.Equal(new DateTime(2016, 1, 1), result.Fields[FieldCode.Year].Date);
        Assert.Equal(3, result.Fields[FieldCode.TrackNo].Number);
        Assert.Equal(DsdMedia.SampleRate, result.Properties!.SampleRate);
        Assert.Equal(TimeSpan.FromSeconds(0.1), result.Properties.Duration);
    }

    [Theory]
    [InlineData("diin.dff")]
    [InlineData("diin.dsd")]
    public void A_dsdiff_file_without_id3_gives_its_diin_title_and_artist(string name)
    {
        var path = DsdMedia.Dsdiff(_folder, name, place: DsdMedia.Id3Place.None, diinTitle: "DIIN Title", diinArtist: "DIIN Artist");

        var result = _reader.Read(path);

        Assert.Equal(TagReadOutcome.Read, result.Outcome);
        Assert.Equal(TagBlocks.Diin, result.Blocks);
        Assert.Equal("DIIN Title", result.Fields[FieldCode.Title].Text);
        Assert.Equal("DIIN Artist", result.Fields[FieldCode.Artist].Text);
        Assert.True(result.Fields[FieldCode.Album].IsEmpty);
    }

    [Fact]
    public void An_untagged_dsdiff_file_reads_with_no_fields()
    {
        var result = _reader.Read(DsdMedia.Dsdiff(_folder, "plain.dff", place: DsdMedia.Id3Place.None));

        Assert.Equal(TagReadOutcome.Read, result.Outcome);
        Assert.Equal(TagBlocks.None, result.Blocks);
        Assert.True(result.Fields[FieldCode.Title].IsEmpty);
    }

    [Fact]
    public void A_dsd_file_of_neither_kind_is_unsupported()
    {
        var path = Path.Combine(_folder, "junk.dsd");
        System.IO.File.WriteAllBytes(path, new byte[30 * 1024]);

        Assert.Equal(TagReadOutcome.Unsupported, _reader.Read(path).Outcome);
    }
}
