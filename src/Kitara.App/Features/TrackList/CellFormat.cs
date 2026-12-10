using System.Globalization;
using Kitara.App.Features.PlayerBar;
using Kitara.Fields;
using Kitara.Library;

namespace Kitara.App.Features.TrackList;

/// <summary>How the track list shows a <b>Field</b> value as cell text.</summary>
public static class CellFormat
{
    /// <summary>
    /// The cell text of <paramref name="value"/> in <paramref name="field"/>'s column: text as is
    /// (a list as <see cref="ListValues.Display(string)"/> shows it), a date as far as it is known (a year alone as "2001"), a time as
    /// m:ss, a number without trailing zeros. Ratings show as stars and Booleans as marks, so they
    /// have no text.
    /// </summary>
    public static string Text(FieldCode field, FieldValue value)
    {
        if (value.IsEmpty) return "";
        if (value.Text is { } text) return ListValues.Display(text);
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
