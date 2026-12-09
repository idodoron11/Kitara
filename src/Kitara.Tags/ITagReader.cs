using Kitara.Fields;

namespace Kitara.Tags;

/// <summary>
/// Reads one media file's <b>Tags</b> as <b>Field</b> values, with its audio properties. The seam
/// the <b>Library</b> reads files through; only the Tags module knows TagLib#.
/// </summary>
public interface ITagReader
{
    /// <summary>
    /// Reads the file at <paramref name="path"/>. Never throws for a bad or unsupported file: the
    /// outcome says what happened.
    /// </summary>
    TagReadResult Read(string path);
}

/// <summary>What reading a file's tags came to.</summary>
public enum TagReadOutcome
{
    /// <summary>The file was opened; its tag fields (possibly none) and audio properties are in the result.</summary>
    Read,

    /// <summary>The file type has no tag support; the result holds no fields and no properties.</summary>
    Unsupported,

    /// <summary>The file could not be read (damaged, not audio, or not accessible); see <see cref="TagReadResult.Error"/>.</summary>
    Unreadable,
}

/// <summary>The tag blocks found in a file.</summary>
[Flags]
public enum TagBlocks
{
    None = 0,
    Id3v1 = 1,
    Id3v2 = 2,
    Ape = 4,

    /// <summary>A Vorbis comment (FLAC, Ogg).</summary>
    Xiph = 8,
}

/// <summary>A file's audio properties, as its stream headers give them; 0 when unknown.</summary>
/// <param name="Bitrate">In kbit/s.</param>
/// <param name="Codec">A short description of the stream's codec.</param>
public sealed record AudioProperties(TimeSpan Duration, int SampleRate, int Channels, int BitDepth, int Bitrate, string Codec);

/// <summary>The result of <see cref="ITagReader.Read"/>.</summary>
/// <param name="Fields">The tag fields read, keyed by <b>Field code</b>; empty unless <see cref="Outcome"/> is Read.</param>
/// <param name="Properties">The audio properties; null when the file could not be opened.</param>
/// <param name="Error">Why the file could not be read; null otherwise.</param>
public sealed record TagReadResult(
    TagReadOutcome Outcome,
    FieldValues Fields,
    AudioProperties? Properties,
    TagBlocks Blocks,
    string? Error)
{
    public static TagReadResult Unsupported(string reason) =>
        new(TagReadOutcome.Unsupported, FieldValues.Empty, null, TagBlocks.None, reason);

    public static TagReadResult Unreadable(string reason) =>
        new(TagReadOutcome.Unreadable, FieldValues.Empty, null, TagBlocks.None, reason);
}
