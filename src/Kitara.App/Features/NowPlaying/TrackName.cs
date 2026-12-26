using Kitara.App.Localisation;
using Kitara.Fields;
using Kitara.Library;

namespace Kitara.App.Features.NowPlaying;

/// <summary>How Kitara names a <b>Track</b> or file in one line.</summary>
public static class TrackName
{
    /// <summary>The <b>Fields</b> that <see cref="Of"/> needs.</summary>
    public static IReadOnlyList<FieldCode> Fields { get; } = [FieldCode.Artist, FieldCode.Title];

    /// <summary>Artist and title; the title alone without an artist, and the file's name without a title.</summary>
    public static string Of(FieldValues fields, string path)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var artist = ListValues.Display(fields.GetList(FieldCode.Artist).Select(value => value.Text));
        return fields[FieldCode.Title].Text is not { } title ? Path.GetFileName(path)
            : artist is null ? title
            : Message.Format(Strings.PlayingArtistAndTitle, ("artist", artist), ("title", title));
    }
}
