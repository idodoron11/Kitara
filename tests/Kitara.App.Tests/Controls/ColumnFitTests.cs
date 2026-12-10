using Kitara.App.Controls.TrackList;

namespace Kitara.App.Tests.Controls;

/// <summary>
/// Auto-fit of the factory Music columns to the panel width (UI-07, milestone 02 spec): the fixed
/// Rating and the clamped Status and Time keep their size, the free columns share the rest in
/// proportion to their factory widths, and the last free column takes the rounding remainder. Widths
/// land on whole device pixels. Expected values are worked by hand from the factory widths
/// (Status 16, Artist 120, Title 160, Album 110, Year 40, Genre 130, Rating 75, Time 45).
/// </summary>
public sealed class ColumnFitTests
{
    public static TheoryData<double, double, int[]> Cases() => new()
    {
        // At the factory total (696) every column keeps its factory width.
        { 696, 1, [16, 120, 160, 110, 40, 130, 75, 45] },
        // 864 px left for the free columns: factor 864 / 560.
        { 1000, 1, [16, 185, 247, 170, 62, 200, 75, 45] },
        // 364 px left: factor 0.65; Album 71.5 rounds up, Genre takes the remainder.
        { 500, 1, [16, 78, 104, 72, 26, 84, 75, 45] },
        // At 150 %: 1044 device pixels; Rating and Time round up, so Genre gets 194.
        { 696, 1.5, [24, 180, 240, 165, 60, 194, 113, 68] },
        // 1500 device pixels; fixed 24 + 113 + 68, so 1295 for the free columns.
        { 1000, 1.5, [24, 278, 370, 254, 93, 300, 113, 68] },
        // 750 device pixels; 545 for the free columns.
        { 500, 1.5, [24, 117, 156, 107, 39, 126, 113, 68] },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Columns_fill_the_panel_with_fixed_columns_kept_and_free_columns_in_proportion(double panel, double scale, int[] devicePixels)
    {
        var widths = ColumnFit.Fit(TrackListColumn.MusicFactory, panel, scale);

        Assert.Equal(devicePixels, widths.Select(w => (int)Math.Round(w * scale)));
        Assert.Equal(Math.Round(panel * scale), Math.Round(widths.Sum() * scale), 6);
        Assert.All(widths, w => Assert.Equal(Math.Round(w * scale), w * scale, 6));
    }

    [Fact]
    public void A_panel_narrower_than_the_fixed_columns_leaves_the_free_columns_empty()
    {
        var widths = ColumnFit.Fit(TrackListColumn.MusicFactory, 100, 1);

        Assert.Equal(new double[] { 16, 0, 0, 0, 0, 0, 75, 45 }, widths);
    }
}
