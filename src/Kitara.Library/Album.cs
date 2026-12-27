using Kitara.Fields;

namespace Kitara.Library;

/// <summary>
/// Which album a <b>Track</b> or file is of: its album's name and its album artist (its artist without
/// one), whatever the letter case. Equal for two of the same album.
/// </summary>
public sealed record Album
{
    /// <summary>The <b>Fields</b> that <see cref="Of"/> needs.</summary>
    public static IReadOnlyList<FieldCode> Fields { get; } = [FieldCode.Album, FieldCode.AlbumArtist, FieldCode.Artist];

    private readonly string key;

    private Album(string key) => this.key = key;

    /// <summary>The album in <paramref name="fields"/>; null without one.</summary>
    public static Album? Of(FieldValues fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        if (fields[FieldCode.Album].Text is not { Length: > 0 } name) return null;
        var artist = Text(fields, FieldCode.AlbumArtist) ?? Text(fields, FieldCode.Artist);
        return new Album((name + ListValues.Separator + artist).ToUpperInvariant());
    }

    private static string? Text(FieldValues fields, FieldCode code) =>
        fields.GetList(code) is [var only] ? only.Text : ListValues.Display(fields.GetList(code).Select(value => value.Text));
}
