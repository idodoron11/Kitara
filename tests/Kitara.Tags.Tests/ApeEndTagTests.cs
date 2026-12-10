using System.Text;
using Kitara.Audio.Tests;
using Kitara.Fields;
using TagLib;

namespace Kitara.Tags.Tests;

/// <summary>
/// TAK, OptimFROG, TTA and AC3 read only their APEv2 tag at the end of the file (LT-25): a
/// trailing ID3v1 tag and Lyrics3 v2 block are stepped over and ID3 tags are ignored. TagLib#
/// gives no audio properties for these types (the Library probes them with Audio). Also
/// <c>.mp3pro</c>, which reads no tags.
/// </summary>
public sealed class ApeEndTagTests : IDisposable
{
    private static readonly string CommittedFolder = Path.Combine(AppContext.BaseDirectory, "Media", "Committed");

    private readonly string _folder = TestMedia.TempFolder();
    private readonly ITagReader _reader = new TagReader();

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData("song.tak")] // committed tone (Audio tests)
    [InlineData("song.tta")] // FFmpeg, now
    [InlineData("song.ac3")] // FFmpeg, now
    public void Gives_its_apev2_tag(string name)
    {
        var result = _reader.Read(WriteApeTag(TaggedMedia.Tone(_folder, name)));

        AssertApeFields(result);
    }

    [Fact]
    public void An_optimfrog_file_gives_its_apev2_tag()
    {
        // The OptimFROG file must be made with the official encoder, which Kitara's tests do not
        // run: the owner commits it (Media/Committed/ORIGIN.txt). The fork's own test covers the
        // reader on a hand-built layout until then.
        var committed = Path.Combine(CommittedFolder, "tone.ofr");
        if (!System.IO.File.Exists(committed)) Assert.Skip("no committed OptimFROG file yet (tone.ofr, see Media/Committed/ORIGIN.txt)");

        var result = _reader.Read(WriteApeTag(TaggedMedia.Committed(_folder, "tone.ofr", "song.ofr")));

        AssertApeFields(result);
    }

    [Theory]
    [InlineData("trailing.tak")]
    [InlineData("trailing.tta")]
    [InlineData("trailing.ac3")]
    public void Steps_over_a_trailing_lyrics3_v2_block_and_id3v1_tag(string name)
    {
        var path = WriteApeTag(TaggedMedia.Tone(_folder, name));
        using (var stream = new FileStream(path, FileMode.Append))
        {
            stream.Write(Lyrics3v2Block("Not read"));
            stream.Write(new TagLib.Id3v1.Tag { Title = "ID3v1 Title", Performers = ["ID3v1 Artist"] }.Render().Data);
        }

        var result = _reader.Read(path);

        AssertApeFields(result);
        Assert.False(result.Blocks.HasFlag(TagBlocks.Id3v1));
    }

    [Fact]
    public void An_id3v2_tag_on_a_tta_file_is_ignored()
    {
        var path = WriteApeTag(TaggedMedia.Tone(_folder, "id3.tta"));
        var id3 = new TagLib.Id3v2.Tag { Title = "ID3v2 Title", Album = "ID3v2 Album", Genres = ["ID3v2 Genre"] }.Render().Data;
        System.IO.File.WriteAllBytes(path, [.. id3, .. System.IO.File.ReadAllBytes(path)]);

        var result = _reader.Read(path);

        AssertApeFields(result);
        Assert.False(result.Blocks.HasFlag(TagBlocks.Id3v2));
        Assert.True(result.Fields[FieldCode.Genre].IsEmpty);
    }

    [Fact]
    public void An_untagged_tta_file_reads_with_no_fields()
    {
        var result = _reader.Read(TaggedMedia.Tone(_folder, "plain.tta"));

        Assert.Equal(TagReadOutcome.Read, result.Outcome);
        Assert.Equal(TagBlocks.None, result.Blocks);
        Assert.Equal(0, result.Fields.Count);
    }

    [Fact]
    public void An_mp3pro_file_gives_no_tag_fields()
    {
        // An MP3 with an ID3v2 tag, named .mp3pro: MP3PRO files are not read for tags (parity).
        var mp3 = TaggedMedia.Mp3(_folder, "song.mp3", new TestTags(Title: "Not read", Artist: "Not read"));
        var path = Path.ChangeExtension(mp3, ".mp3pro");
        System.IO.File.Move(mp3, path);

        var result = _reader.Read(path);

        Assert.NotEqual(TagReadOutcome.Unreadable, result.Outcome);
        Assert.Equal(0, result.Fields.Count);
        Assert.Null(result.Properties);
    }

    private static string WriteApeTag(string path) => TaggedMedia.Edit(path, file =>
    {
        var ape = file.Tag<TagLib.Ape.Tag>(TagTypes.Ape);
        ape.SetValue("Title", "APE Title");
        ape.SetValue("Artist", "APE Artist");
        ape.SetValue("Album", "APE Album");
        ape.SetValue("Track", "4");
    });

    private static void AssertApeFields(TagReadResult result)
    {
        Assert.Equal(TagReadOutcome.Read, result.Outcome);
        Assert.Equal(TagBlocks.Ape, result.Blocks);
        Assert.Equal("APE Title", result.Fields[FieldCode.Title].Text);
        Assert.Equal("APE Artist", result.Fields[FieldCode.Artist].Text);
        Assert.Equal("APE Album", result.Fields[FieldCode.Album].Text);
        Assert.Equal(4, result.Fields[FieldCode.TrackNo].Number);
        Assert.Null(result.Properties);
    }

    /// <summary>A Lyrics3 v2 block (one LYR field), as it sits before an ID3v1 tag.</summary>
    private static byte[] Lyrics3v2Block(string lyrics)
    {
        var body = $"LYRICSBEGINLYR{lyrics.Length:D5}{lyrics}";
        return Encoding.ASCII.GetBytes($"{body}{body.Length:D6}LYRICS200");
    }
}
