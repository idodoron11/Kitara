using Kitara.Tags.Reading;

namespace Kitara.Tags;

/// <summary>
/// Reads tags with TagLib# (Kitara's fork). Every tag block the file type carries is read and
/// merged per <b>Field</b> (ID3v2 > APEv2 > ID3v1), by LT-26's core mappings per format; tags with
/// no field go to OtherTags. Any exception reading a file, except cancellation and runtime failures,
/// makes it Unreadable. Thread-safe: every call opens its own file.
/// </summary>
public sealed class TagReader : ITagReader
{
    // The fork's readers for Speex, Ogg FLAC, DSDIFF and .dsd are registered, not built in.
    static TagReader() => TagLib.AdditionalFormats.Register();

    /// <inheritdoc />
    public TagReadResult Read(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        try
        {
            using var file = TagLib.File.Create(path);
            var formats = TagFormats.For(Path.GetExtension(path));
            var blocks = TagFormats.ReadBlocks(file, formats);
            var damage = file.PossiblyCorrupt ? string.Join("; ", file.CorruptionReasons) : null;
            return new TagReadResult(
                damage is null ? TagReadOutcome.Read : TagReadOutcome.Damaged,
                BlockMerge.Merge(blocks),
                // Untagged types (.mka, .webm, .aac): the Library probes them with Kitara's FFmpeg,
                // which also plays them (TagLib#'s ADTS length, for one, is a rough guess).
                formats.Count == 0 ? null : ReadProperties(file.Properties),
                BlocksOf(file, formats),
                damage);
        }
        catch (TagLib.UnsupportedFormatException ex)
        {
            return TagReadResult.Unsupported(ex.Message);
        }
        catch (Exception ex) when (ex is TagLib.CorruptFileException or IOException or UnauthorizedAccessException)
        {
            return TagReadResult.Unreadable(ex.Message);
        }
        catch (Exception ex) when (!IsFatal(ex))
        {
            // TagLib# throws plain runtime exceptions (ArgumentOutOfRange, Overflow, IndexOutOfRange,
            // KeyNotFound, ...) on malformed data: the file is unreadable, the Scan goes on.
            return TagReadResult.Unreadable($"{ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>Exceptions no file causes, which must reach the caller: cancellation and runtime failures.</summary>
    private static bool IsFatal(Exception ex) =>
        ex is OperationCanceledException or OutOfMemoryException or InsufficientExecutionStackException
            or AccessViolationException or ThreadInterruptedException;

    private static AudioProperties? ReadProperties(TagLib.Properties? properties) =>
        properties is null
            ? null
            : new AudioProperties(
                properties.Duration,
                properties.AudioSampleRate,
                properties.AudioChannels,
                properties.BitsPerSample,
                properties.AudioBitrate,
                properties.Description ?? "");

    /// <summary>
    /// The blocks of the tag formats Kitara reads for the type that the file holds (empty ones too),
    /// so a block Kitara ignores (an ID3v2 tag in front of a FLAC, say) leaves the file untagged.
    /// </summary>
    private static TagBlocks BlocksOf(TagLib.File file, IReadOnlyList<TagLib.TagTypes> formats)
    {
        var types = file.TagTypesOnDisk;
        var read = TagLib.TagTypes.None;
        foreach (var format in formats) read |= format;
        types &= read;
        var blocks = TagFormats.DiinOf(file) is null ? TagBlocks.None : TagBlocks.Diin;
        if (types.HasFlag(TagLib.TagTypes.Id3v1)) blocks |= TagBlocks.Id3v1;
        if (types.HasFlag(TagLib.TagTypes.Id3v2)) blocks |= TagBlocks.Id3v2;
        if (types.HasFlag(TagLib.TagTypes.Ape)) blocks |= TagBlocks.Ape;
        if (types.HasFlag(TagLib.TagTypes.Xiph)) blocks |= TagBlocks.Xiph;
        if (types.HasFlag(TagLib.TagTypes.Apple)) blocks |= TagBlocks.Mp4;
        if (types.HasFlag(TagLib.TagTypes.Asf)) blocks |= TagBlocks.Asf;
        if (types.HasFlag(TagLib.TagTypes.RiffInfo)) blocks |= TagBlocks.RiffInfo;
        return blocks;
    }
}
