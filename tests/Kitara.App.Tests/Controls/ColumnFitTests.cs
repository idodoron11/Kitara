using Kitara.App.Controls.TrackList;

namespace Kitara.App.Tests.Controls;

/// <summary>
/// Auto-fit of the factory Music columns to the panel width (UI-07, milestone 02 spec): a column
/// with a minimum or maximum (Status 15-16, Rating fixed 75, Time at least 37) is scaled by panel
/// width ÷ factory total (696) and clamped; the free columns share the rest in proportion to their
/// factory widths, and the last free column (Genre) takes the remainder. Widths land on whole
/// device pixels. Expected values are worked by hand from the factory widths (Status 16, Artist 120,
/// Title 160, Album 110, Year 40, Genre 130, Rating 75, Time 45).
/// </summary>
public sealed class ColumnFitTests
{
    public static TheoryData<double, double, int[]> Cases() => new()
    {
        // At the factory total (696) every column keeps its factory width.
        { 696, 1, [16, 120, 160, 110, 40, 130, 75, 45] },
        // Wide: factor 1000 / 696; Time grows to 64.66 → 65, Status stays at its maximum 16;
        // 844 px for the free columns.
        { 1000, 1, [16, 181, 241, 166, 60, 196, 75, 65] },
        // Between: factor 600 / 696; Time 38.79 → 39, Status 13.8 → its minimum 15; 471 px free.
        { 600, 1, [15, 101, 135, 93, 34, 108, 75, 39] },
        // Narrow: factor 500 / 696; Time 32.3 stops at 37, Status at 15; 373 px free.
        { 500, 1, [15, 80, 107, 73, 27, 86, 75, 37] },
        // At 150 %: 1044 device pixels; Rating 112.5 and Time 67.5 round up, so Genre gets 194.
        { 696, 1.5, [24, 180, 240, 165, 60, 194, 113, 68] },
        // 1500 device pixels; Time 64.66 × 1.5 → 97; 1266 for the free columns.
        { 1000, 1.5, [24, 271, 362, 249, 90, 294, 113, 97] },
        // 750 device pixels; Status 15 × 1.5 → 23, Time 37 × 1.5 → 56; 558 for the free columns.
        { 500, 1.5, [23, 120, 159, 110, 40, 129, 113, 56] },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Columns_fill_the_panel_with_clamped_columns_scaled_and_free_columns_in_proportion(double panel, double scale, int[] devicePixels)
    {
        var widths = ColumnFit.Fit(TrackListColumn.MusicFactory, panel, scale);

        Assert.Equal(devicePixels, widths.Select(w => (int)Math.Round(w * scale)));
        Assert.Equal(Math.Round(panel * scale), Math.Round(widths.Sum() * scale), 6);
        Assert.All(widths, w => Assert.Equal(Math.Round(w * scale), w * scale, 6));
    }

    [Fact]
    public void A_panel_narrower_than_the_clamped_columns_leaves_the_free_columns_empty()
    {
        var widths = ColumnFit.Fit(TrackListColumn.MusicFactory, 100, 1);

        Assert.Equal(new double[] { 15, 0, 0, 0, 0, 0, 75, 37 }, widths);
    }
}
