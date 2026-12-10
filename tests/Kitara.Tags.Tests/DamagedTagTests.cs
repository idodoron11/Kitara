using Kitara.Audio.Tests;
using Kitara.Fields;

namespace Kitara.Tags.Tests;

/// <summary>Files whose tags are damaged, read through <see cref="ITagReader"/>.</summary>
public sealed class DamagedTagTests : IDisposable
{
    private readonly string _folder = TestMedia.TempFolder();
    private readonly ITagReader _reader = new TagReader();

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void A_damaged_id3v2_frame_gives_a_partial_result_with_the_frames_before_it()
    {
        // The committed file's TALB frame claims a size far past the end of its tag (ORIGIN.txt).
        var result = _reader.Read(TaggedMedia.Committed(_folder, "damaged-id3v2.mp3"));

        Assert.Equal(TagReadOutcome.Damaged, result.Outcome);
        Assert.False(string.IsNullOrEmpty(result.Error));
        Assert.Equal("Survivor", result.Fields[FieldCode.Title].Text);
        Assert.Equal("Damaged Tagger", result.Fields[FieldCode.Artist].Text);
        Assert.True(result.Fields[FieldCode.Album].IsEmpty);
        var properties = Assert.IsType<AudioProperties>(result.Properties);
        Assert.Equal(44100, properties.SampleRate);
    }
}
