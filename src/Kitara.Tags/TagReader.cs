using Kitara.Fields;

namespace Kitara.Tags;

/// <summary>
/// Reads tags with TagLib# (Kitara's fork). Milestone 02's first cut reads the basic fields
/// (Title, Artist, Album, Album Artist, Year, Genre, disc and track numbers) through TagLib#'s
/// combined tag, and the audio properties. Thread-safe: every call opens its own file.
/// </summary>
public sealed class TagReader : ITagReader
{
    /// <inheritdoc />
    public TagReadResult Read(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        try
        {
            using var file = TagLib.File.Create(path);
            return new TagReadResult(
                TagReadOutcome.Read,
                ReadFields(file.Tag),
                ReadProperties(file.Properties),
                BlocksOf(file.TagTypesOnDisk),
                Error: null);
        }
        catch (TagLib.UnsupportedFormatException ex)
        {
            return TagReadResult.Unsupported(ex.Message);
        }
        catch (Exception ex) when (ex is TagLib.CorruptFileException or IOException or UnauthorizedAccessException)
        {
            return TagReadResult.Unreadable(ex.Message);
        }
    }

    private static FieldValues ReadFields(TagLib.Tag tag)
    {
        var fields = new FieldValues.Builder()
            .Set(FieldCode.Title, Text(tag.Title))
            .SetList(FieldCode.Artist, tag.Performers.Select(Text))
            .Set(FieldCode.Album, Text(tag.Album))
            .SetList(FieldCode.AlbumArtist, tag.AlbumArtists.Select(Text))
            .SetList(FieldCode.Genre, tag.Genres.Select(Text));
        if (tag.Year > 0)
        {
            fields.Set(FieldCode.Year, FieldValue.FromDate(new DateTime((int)tag.Year, 1, 1), DatePrecision.Year));
        }

        if (tag.Disc > 0)
        {
            fields.Set(FieldCode.DiscNo, FieldValue.FromNumber(tag.Disc));
        }

        if (tag.Track > 0)
        {
            fields.Set(FieldCode.TrackNo, FieldValue.FromNumber(tag.Track));
        }

        return fields.Build();
    }

    private static FieldValue Text(string? value) => FieldValue.FromString(value?.Trim());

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

    private static TagBlocks BlocksOf(TagLib.TagTypes types)
    {
        var blocks = TagBlocks.None;
        if (types.HasFlag(TagLib.TagTypes.Id3v1)) blocks |= TagBlocks.Id3v1;
        if (types.HasFlag(TagLib.TagTypes.Id3v2)) blocks |= TagBlocks.Id3v2;
        if (types.HasFlag(TagLib.TagTypes.Ape)) blocks |= TagBlocks.Ape;
        if (types.HasFlag(TagLib.TagTypes.Xiph)) blocks |= TagBlocks.Xiph;
        return blocks;
    }
}
