using Kitara.Fields;

namespace Kitara.Library;

/// <summary>
/// Which album a <b>Track</b> or file belongs to: the album's name with its album artist, or with the
/// artist when no album artist is tagged. Two with equal keys are on the same album.
/// </summary>
/// <param name="Artist">The album artists (or artists), joined as <see cref="ListValues.Join"/> does; empty when there are none.</param>
/// <param name="Album">The album's name.</param>
public readonly record struct AlbumKey(string Artist, string Album)
{
    /// <summary>The <b>Fields</b> a key is made from.</summary>
    public static IReadOnlyList<FieldCode> Fields { get; } = [FieldCode.Album, FieldCode.AlbumArtist, FieldCode.Artist];

    /// <summary>The album of a Track or file holding <paramref name="fields"/> (at least <see cref="Fields"/>); null when it names no album.</summary>
    public static AlbumKey? Of(FieldValues fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        if (fields[FieldCode.Album].Text is not { } album) return null;
        var artists = fields.GetList(FieldCode.AlbumArtist) is { Count: > 0 } albumArtists ? albumArtists : fields.GetList(FieldCode.Artist);
        return new AlbumKey(artists.Count == 0 ? "" : ListValues.Join(artists).Text ?? "", album);
    }
}
