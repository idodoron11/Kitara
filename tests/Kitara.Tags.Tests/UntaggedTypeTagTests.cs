using Kitara.Audio.Tests;

namespace Kitara.Tags.Tests;

/// <summary>
/// Types with no tag format give no tag fields and no audio properties: the Library probes them
/// with Kitara's FFmpeg and takes the file name as title.
/// </summary>
public sealed class UntaggedTypeTagTests : IDisposable
{
    private readonly string _folder = TestMedia.TempFolder();
    private readonly ITagReader _reader = new TagReader();

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData("song.mka", "matroska", "vorbis")]
    [InlineData("song.webm", "webm", "opus")]
    [InlineData("song.aac", "adts", "aac")]
    public void An_untagged_type_gives_no_fields_and_no_properties(string name, string muxer, string encoder)
    {
        var path = EncodedMedia.Write(Path.Combine(_folder, name), muxer, encoder, 48000, 3 * 48000);

        var result = _reader.Read(path);

        Assert.Equal(TagReadOutcome.Read, result.Outcome);
        Assert.Equal(0, result.Fields.Count);
        Assert.Equal(TagBlocks.None, result.Blocks);
        Assert.Null(result.Properties);
    }
}
