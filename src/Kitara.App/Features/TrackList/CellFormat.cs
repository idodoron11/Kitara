using System.Globalization;
using Kitara.App.Features.PlayerBar;
using Kitara.Fields;

namespace Kitara.App.Features.TrackList;

/// <summary>How the track list shows a <b>Field</b> value as cell text.</summary>
public static class CellFormat
{
    /// <summary>The separator between the values of a <b>Multi-value field</b> as stored (ADR 0002).</summary>
    private const char ListSeparator = '\u001F';

    /// <summary>
    /// The cell text of <paramref name="value"/> in <paramref name="field"/>'s column: text as is
    /// (a list joined with "; "), a date as far as it is known (a year alone as "2001"), a time as
    /// m:ss, a number without trailing zeros. Ratings show as stars and Booleans as marks, so they
    /// have no text.
    /// </summary>
    public static string Text(FieldCode field, FieldValue value)
    {
        if (value.IsEmpty) return "";
        if (value.Text is { } text) return text.Replace(ListSeparator.ToString(), "; ", StringComparison.Ordinal);
        if (value.Time is { } time) return PlayerBarViewModel.FormatTime(time);
        if (value.Number is { } number) return number.ToString("0.##", CultureInfo.CurrentCulture);
        if (value.Date is { } date)
        {
            return value.DatePrecision switch
            {
                DatePrecision.Year => date.ToString("yyyy", CultureInfo.InvariantCulture),
                DatePrecision.Month => date.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                DatePrecision.Day => date.ToString("d", CultureInfo.CurrentCulture),
                _ => date.ToString("g", CultureInfo.CurrentCulture),
            };
        }

        return "";
    }
}
