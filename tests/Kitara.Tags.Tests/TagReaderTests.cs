using Kitara.Audio.Tests;
using Kitara.Fields;

namespace Kitara.Tags.Tests;

/// <summary>Tags read through the public <see cref="ITagReader"/> from generated, tagged media.</summary>
public sealed class TagReaderTests : IDisposable
{
    private static readonly TestTags Basic = new(
        Title: "Kathy's Song",
        Artist: "Simon & Garfunkel",
        Album: "Sounds of Silence",
        AlbumArtist: "Simon & Garfunkel",
        Year: 1966,
        Genre: "Folk",
        DiscNo: 1,
        TrackNo: 7);

    private readonly string _folder = TestMedia.TempFolder();
    private readonly ITagReader _reader = new TagReader();

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void An_mp3_gives_its_id3v2_fields_and_audio_properties()
    {
        var result = _reader.Read(TaggedMedia.Mp3(_folder, "song.mp3", Basic));

        Assert.Equal(TagReadOutcome.Read, result.Outcome);
        Assert.True(result.Blocks.HasFlag(TagBlocks.Id3v2));
        AssertBasicFields(result.Fields);
        var properties = Assert.IsType<AudioProperties>(result.Properties);
        Assert.Equal(44100, properties.SampleRate);
        Assert.Equal(2, properties.Channels);
        Assert.Equal(128, properties.Bitrate);
        Assert.InRange(properties.Duration.TotalSeconds, 2.9, 3.1);
        Assert.False(string.IsNullOrEmpty(properties.Codec));
    }

    [Fact]
    public void A_flac_gives_its_vorbis_comment_fields_and_audio_properties()
    {
        var result = _reader.Read(TaggedMedia.Flac(_folder, "song.flac", Basic));

        Assert.Equal(TagReadOutcome.Read, result.Outcome);
        Assert.True(result.Blocks.HasFlag(TagBlocks.Xiph));
        AssertBasicFields(result.Fields);
        var properties = Assert.IsType<AudioProperties>(result.Properties);
        Assert.Equal(44100, properties.SampleRate);
        Assert.Equal(2, properties.Channels);
        Assert.Equal(16, properties.BitDepth);
        Assert.InRange(properties.Duration.TotalSeconds, 2.99, 3.01);
    }

    [Fact]
    public void Fields_missing_from_the_tag_read_as_empty()
    {
        var result = _reader.Read(TaggedMedia.Flac(_folder, "untitled.flac", new TestTags(Title: "Only a title")));

        Assert.Equal("Only a title", result.Fields[FieldCode.Title].Text);
        Assert.True(result.Fields[FieldCode.Artist].IsEmpty);
        Assert.True(result.Fields[FieldCode.Year].IsEmpty);
        Assert.True(result.Fields[FieldCode.TrackNo].IsEmpty);
    }

    [Fact]
    public void A_file_that_is_not_audio_is_unreadable_with_a_reason()
    {
        var path = Path.Combine(_folder, "not-audio.mp3");
        File.WriteAllBytes(path, new byte[30_000]);

        var result = _reader.Read(path);

        Assert.Equal(TagReadOutcome.Unreadable, result.Outcome);
        Assert.Equal(0, result.Fields.Count);
        Assert.Null(result.Properties);
        Assert.False(string.IsNullOrEmpty(result.Error));
    }

    [Fact]
    public void A_file_that_makes_taglib_throw_an_unexpected_exception_is_unreadable_with_a_reason()
    {
        // An ASF header object GUID cut short: TagLib# throws ArgumentOutOfRangeException (not one
        // of its own exceptions) reading past the end of the file.
        var path = Path.Combine(_folder, "truncated.wma");
        File.WriteAllBytes(path, Convert.FromHexString("314FA51E69194DBDF4"));

        var result = _reader.Read(path);

        Assert.Equal(TagReadOutcome.Unreadable, result.Outcome);
        Assert.Equal(0, result.Fields.Count);
        Assert.False(string.IsNullOrEmpty(result.Error));
    }

    private static void AssertBasicFields(FieldValues fields)
    {
        Assert.Equal("Kathy's Song", fields[FieldCode.Title].Text);
        Assert.Equal("Simon & Garfunkel", fields[FieldCode.Artist].Text);
        Assert.Equal("Sounds of Silence", fields[FieldCode.Album].Text);
        Assert.Equal("Simon & Garfunkel", fields[FieldCode.AlbumArtist].Text);
        Assert.Equal(new DateTime(1966, 1, 1), fields[FieldCode.Year].Date);
        Assert.Equal(DatePrecision.Year, fields[FieldCode.Year].DatePrecision);
        Assert.Equal("Folk", fields[FieldCode.Genre].Text);
        Assert.Equal(1, fields[FieldCode.DiscNo].Number);
        Assert.Equal(7, fields[FieldCode.TrackNo].Number);
    }
}
