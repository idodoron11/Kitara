using System.Globalization;
using Kitara.Fields;

namespace Kitara.Library.Storage;

/// <summary>
/// Converts <b>Field</b> values to and from their <c>track</c> column. Text joins a
/// <b>Multi-value field</b>'s list with U+001F (ADR 0002); a Date is ISO text as long as its
/// precision (<c>2001</c>, <c>2001-05</c>, <c>2001-05-17</c>, <c>2001-05-17T10:30:00</c>); a Time is
/// ticks; a Number is a real; a Rating or Boolean an integer.
/// </summary>
internal static class ColumnValues
{
    /// <summary>The separator between the values of a Multi-value field in its column.</summary>
    public const char ListSeparator = '\u001F';

    private const string YearFormat = "yyyy";
    private const string MonthFormat = "yyyy-MM";
    private const string DayFormat = "yyyy-MM-dd";
    private const string FullFormat = "yyyy-MM-dd'T'HH:mm:ss";

    /// <summary>The column value for the field's values; <see cref="DBNull"/> when there are none.</summary>
    public static object ToColumn(FieldDefinition field, IReadOnlyList<FieldValue> values)
    {
        if (values.Count == 0) return DBNull.Value;
        var first = values[0];
        return field.DataType switch
        {
            FieldDataType.Number => first.Number ?? (object)DBNull.Value,
            FieldDataType.Rating => first.Rating ?? (object)DBNull.Value,
            FieldDataType.Boolean => first.Boolean is { } flag ? (flag ? 1L : 0L) : DBNull.Value,
            FieldDataType.Time => first.Time?.Ticks ?? (object)DBNull.Value,
            FieldDataType.Date => first.Date is { } date ? FormatDate(date, first.DatePrecision) : DBNull.Value,
            _ => string.Join(ListSeparator, values.Select(value => value.Text)),
        };
    }

    /// <summary>The field value a raw column value holds; <see cref="FieldValue.Empty"/> for null.</summary>
    public static FieldValue FromColumn(FieldDataType type, object? raw)
    {
        if (raw is null or DBNull) return FieldValue.Empty;
        return type switch
        {
            FieldDataType.Number => FieldValue.FromNumber(Convert.ToDouble(raw, CultureInfo.InvariantCulture)),
            FieldDataType.Rating => FieldValue.FromRating(Convert.ToInt32(raw, CultureInfo.InvariantCulture)),
            FieldDataType.Boolean => FieldValue.FromBoolean(Convert.ToInt64(raw, CultureInfo.InvariantCulture) != 0),
            FieldDataType.Time => FieldValue.FromTime(TimeSpan.FromTicks(Convert.ToInt64(raw, CultureInfo.InvariantCulture))),
            FieldDataType.Date => ParseDate((string)raw),
            _ => FieldValue.FromString((string)raw),
        };
    }

    private static string FormatDate(DateTime date, DatePrecision precision) =>
        date.ToString(
            precision switch
            {
                DatePrecision.Year => YearFormat,
                DatePrecision.Month => MonthFormat,
                DatePrecision.Day => DayFormat,
                _ => FullFormat,
            },
            CultureInfo.InvariantCulture);

    private static FieldValue ParseDate(string text)
    {
        var (format, precision) = text.Length switch
        {
            4 => (YearFormat, DatePrecision.Year),
            7 => (MonthFormat, DatePrecision.Month),
            10 => (DayFormat, DatePrecision.Day),
            _ => (FullFormat, DatePrecision.Full),
        };
        return DateTime.TryParseExact(text, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? FieldValue.FromDate(date, precision)
            : FieldValue.Empty;
    }
}
