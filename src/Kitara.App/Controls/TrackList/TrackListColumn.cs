using Avalonia.Layout;
using Kitara.Fields;

namespace Kitara.App.Controls.TrackList;

/// <summary>One column of the track list.</summary>
/// <param name="Header">The header text; blank for the Status column.</param>
/// <param name="Field">The <b>Field</b> the column shows; null for the Status column (it draws the playing marker).</param>
/// <param name="Width">The width in 96-DPI pixels (device-independent pixels).</param>
/// <param name="Alignment">Where the cell text sits.</param>
public sealed record TrackListColumn(string Header, FieldCode? Field, double Width, HorizontalAlignment Alignment)
{
    /// <summary>
    /// The factory Music columns of the Track details view (UI-07): Status, Artist, Title, Album,
    /// Year, Genre, Rating, Time. Only Time is right-aligned. Shown at these widths; milestone 02's
    /// ticket 13 fits them to the panel as proportions.
    /// </summary>
    public static IReadOnlyList<TrackListColumn> MusicFactory { get; } =
    [
        new("", null, 16, HorizontalAlignment.Left),
        new("Artist", FieldCode.Artist, 120, HorizontalAlignment.Left),
        new("Title", FieldCode.Title, 160, HorizontalAlignment.Left),
        new("Album", FieldCode.Album, 110, HorizontalAlignment.Left),
        new("Year", FieldCode.Year, 40, HorizontalAlignment.Left),
        new("Genre", FieldCode.Genre, 130, HorizontalAlignment.Left),
        new("Rating", FieldCode.Rating, 75, HorizontalAlignment.Left),
        new("Time", FieldCode.FileDuration, 45, HorizontalAlignment.Right),
    ];
}
