namespace Kitara.App.Controls.TrackList;

/// <summary>
/// Auto-fit ("keep columns fitted to panel width", on by factory; UI-07 and the milestone 02 spec):
/// the columns fill the panel width. A column with a minimum or maximum (the fixed Rating, the
/// clamped Status and Time) is scaled by panel width ÷ total width and clamped, so Time grows and
/// shrinks with the panel down to its minimum; the free columns share the rest in proportion to
/// their widths, and the last free column takes the remainder. Widths are in 96-DPI pixels and land
/// on whole device pixels at the given render scaling. Each fit starts from the columns' own widths,
/// so the result depends only on the panel width, never on earlier fits.
/// </summary>
internal static class ColumnFit
{
    /// <summary>
    /// The width of each column, in device-independent pixels, for a panel
    /// <paramref name="panelWidth"/> wide at <paramref name="scale"/> device pixels per
    /// device-independent pixel. With less room than the clamped columns need at their minimums, the free columns get none.
    /// </summary>
    public static double[] Fit(IReadOnlyList<TrackListColumn> columns, double panelWidth, double scale)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(scale);
        var device = new double[columns.Count];
        var panel = Math.Round(Math.Max(0, panelWidth) * scale, MidpointRounding.AwayFromZero);
        var total = columns.Sum(column => column.Width);
        var factor = total > 0 ? panel / (total * scale) : 0;
        double used = 0, freeTotal = 0;
        var lastFree = -1;
        for (var c = 0; c < columns.Count; c++)
        {
            var column = columns[c];
            if (!column.IsClamped)
            {
                freeTotal += column.Width;
                lastFree = c;
                continue;
            }

            var width = Math.Clamp(column.Width * factor, column.MinWidth ?? 0, column.MaxWidth ?? double.MaxValue);
            device[c] = Math.Round(width * scale, MidpointRounding.AwayFromZero);
            used += device[c];
        }

        var rest = Math.Max(0, panel - used);
        if (freeTotal > 0)
        {
            double given = 0;
            for (var c = 0; c < lastFree; c++)
            {
                if (columns[c].IsClamped) continue;
                device[c] = Math.Round(rest * columns[c].Width / freeTotal, MidpointRounding.AwayFromZero);
                given += device[c];
            }

            device[lastFree] = Math.Max(0, rest - given);
        }

        return [.. device.Select(d => d / scale)];
    }
}
