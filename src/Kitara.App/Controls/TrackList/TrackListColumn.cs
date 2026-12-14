using Avalonia.Layout;
using Kitara.App.Localisation;
using Kitara.Fields;

namespace Kitara.App.Controls.TrackList;

/// <summary>One column of the track list.</summary>
/// <param name="Header">The header text; blank for the Status column.</param>
/// <param name="Field">The <b>Field</b> the column shows; null for the Status column (it draws the playing marker).</param>
/// <param name="Width">The width in 96-DPI pixels (device-independent pixels); under auto-fit, a proportion.</param>
/// <param name="Alignment">Where the cell text sits.</param>
/// <param name="MinWidth">The narrowest the column may be, in 96-DPI pixels; null for no minimum.</param>
/// <param name="MaxWidth">The widest the column may be, in 96-DPI pixels; null for no maximum.</param>
public sealed record TrackListColumn(
    string Header,
    FieldCode? Field,
    double Width,
    HorizontalAlignment Alignment,
    double? MinWidth = null,
    double? MaxWidth = null)
{
    /// <summary>
    /// Whether the column has a minimum or a maximum. Auto-fit scales such a column with the panel
    /// and clamps it; the other columns share the rest of the panel (<see cref="ColumnFit"/>).
    /// </summary>
    public bool IsClamped => MinWidth is not null || MaxWidth is not null;

    /// <summary>
    /// The factory Music columns of the Track details view: Status, Artist, Title, Album,
    /// Year, Genre, Rating, Time, with their factory widths (Status fixed 16, Rating fixed, Time at
    /// least 37). Only Time is right-aligned. The track list fits them to the panel
    /// (<see cref="ColumnFit"/>). The headers are in the current UI language.
    /// </summary>
    public static IReadOnlyList<TrackListColumn> MusicFactory =>
    [
        new("", null, 16, HorizontalAlignment.Left, MinWidth: 16, MaxWidth: 16),
        new(Strings.ColumnArtist, FieldCode.Artist, 120, HorizontalAlignment.Left),
        new(Strings.ColumnTitle, FieldCode.Title, 160, HorizontalAlignment.Left),
        new(Strings.ColumnAlbum, FieldCode.Album, 110, HorizontalAlignment.Left),
        new(Strings.ColumnYear, FieldCode.Year, 40, HorizontalAlignment.Left),
        new(Strings.ColumnGenre, FieldCode.Genre, 130, HorizontalAlignment.Left),
        new(Strings.ColumnRating, FieldCode.Rating, 75, HorizontalAlignment.Left, MinWidth: 75, MaxWidth: 75),
        new(Strings.ColumnTime, FieldCode.FileDuration, 45, HorizontalAlignment.Right, MinWidth: 37),
    ];
}
