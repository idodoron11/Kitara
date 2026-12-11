using Kitara.Audio;

namespace Kitara.Audio.Tests;

/// <summary>Which files Kitara offers to open (dialog filter, drops): the extensions of milestone 01.</summary>
public sealed class SupportedFilesTests
{
    [Theory]
    [InlineData("song.mp3")]
    [InlineData("song.flac")]
    [InlineData("SONG.FLAC")]
    [InlineData("song.m4a")]
    [InlineData("song.mp+")]
    [InlineData("song.aiff")]
    [InlineData("song.wav")]
    [InlineData("song.wma")]
    public void A_pb01_extension_of_this_milestone_is_supported_in_any_case(string name) =>
        Assert.True(SupportedFiles.IsSupported(Path.Combine("music", name)));

    [Theory]
    [InlineData("cover.jpg")]
    [InlineData("notes.txt")]
    [InlineData("track01.cda")] // the CD milestone
    [InlineData("list.asx")] // the playlist milestones
    [InlineData("song.dsf")] // DSD, milestone 19
    [InlineData("song.mid")] // MIDI, milestone 19
    [InlineData("song.ofr")] // OptimFROG, not decided yet
    [InlineData("flac")]
    [InlineData("")]
    public void Other_files_are_not_supported(string name) =>
        Assert.False(SupportedFiles.IsSupported(name));

    [Fact]
    public void The_extensions_are_lowercase_with_a_leading_dot_and_unique()
    {
        Assert.NotEmpty(SupportedFiles.Extensions);
        Assert.All(SupportedFiles.Extensions, e => Assert.Matches(@"^\.[a-z0-9+]+$", e));
        Assert.Equal(SupportedFiles.Extensions.Count, SupportedFiles.Extensions.Distinct().Count());
    }
}
