using System.Globalization;

namespace Kitara.Fields;

/// <summary>
/// One typed value of a <b>Field</b>, or <see cref="Empty"/>. Values sort and compare through
/// <see cref="FieldValueComparer"/>, by the data type of their field (LT-07).
/// </summary>
public readonly struct FieldValue
{
    private readonly double number;
    private readonly DateTime date;
    private readonly TimeSpan time;

    private FieldValue(
        ValueKind kind,
        string? text = null,
        double number = 0,
        DateTime date = default,
        DatePrecision precision = default,
        TimeSpan time = default)
    {
        Kind = kind;
        Text = text;
        this.number = number;
        this.date = date;
        DatePrecision = precision;
        this.time = time;
    }

    internal enum ValueKind
    {
        Empty,
        Text,
        Number,
        Date,
        Time,
        Rating,
        Boolean,
    }

    /// <summary>No value. Sorts before every other value.</summary>
    public static FieldValue Empty => default;

    /// <summary>Whether this is <see cref="Empty"/>.</summary>
    public bool IsEmpty => Kind == ValueKind.Empty;

    /// <summary>The text of a String, Enum or Url value; null otherwise.</summary>
    public string? Text { get; }

    /// <summary>The number of a Number value; null otherwise.</summary>
    public double? Number => Kind == ValueKind.Number ? number : null;

    /// <summary>The date of a Date value, cut to its <see cref="DatePrecision"/>; null otherwise.</summary>
    public DateTime? Date => Kind == ValueKind.Date ? date : null;

    /// <summary>How much of a Date value is known; meaningless for other values.</summary>
    public DatePrecision DatePrecision { get; }

    /// <summary>The duration of a Time value; null otherwise.</summary>
    public TimeSpan? Time => Kind == ValueKind.Time ? time : null;

    /// <summary>The rating of a Rating value, 0-100 in steps of 10 (half stars); null otherwise.</summary>
    public int? Rating => Kind == ValueKind.Rating ? (int)number : null;

    /// <summary>The flag of a Boolean value; null otherwise.</summary>
    public bool? Boolean => Kind == ValueKind.Boolean ? number != 0 : null;

    internal ValueKind Kind { get; }

    internal TimeSpan RawTime => time;

    internal DateTime RawDate => date;

    internal double RawNumber => number;

    /// <summary>A text value; null or "" give <see cref="Empty"/>.</summary>
    public static FieldValue FromString(string? text) =>
        string.IsNullOrEmpty(text) ? Empty : new FieldValue(ValueKind.Text, text: text);

    /// <summary>A number value.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The number is not finite.</exception>
    public static FieldValue FromNumber(double number) =>
        double.IsFinite(number)
            ? new FieldValue(ValueKind.Number, number: number)
            : throw new ArgumentOutOfRangeException(nameof(number), number, "A field number must be finite.");

    /// <summary>A date value known to the given precision; the parts finer than it are dropped.</summary>
    public static FieldValue FromDate(DateTime date, DatePrecision precision)
    {
        var known = precision switch
        {
            DatePrecision.Year => new DateTime(date.Year, 1, 1),
            DatePrecision.Month => new DateTime(date.Year, date.Month, 1),
            DatePrecision.Day => date.Date,
            DatePrecision.Full => date,
            _ => throw new ArgumentOutOfRangeException(nameof(precision), precision, "Unknown date precision."),
        };
        return new FieldValue(ValueKind.Date, date: known, precision: precision);
    }

    /// <summary>A time (duration or offset) value.</summary>
    public static FieldValue FromTime(TimeSpan time) => new(ValueKind.Time, time: time);

    /// <summary>
    /// A rating value: 0-100 in steps of 10, one step per half star (LT-06); -1 (no rating) gives
    /// <see cref="Empty"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The rating is not -1 or 0-100 in steps of 10.</exception>
    public static FieldValue FromRating(int rating) => rating switch
    {
        -1 => Empty,
        >= 0 and <= 100 when rating % 10 == 0 => new FieldValue(ValueKind.Rating, number: rating),
        _ => throw new ArgumentOutOfRangeException(nameof(rating), rating, "A rating is -1 or 0-100 in steps of 10."),
    };

    /// <summary>
    /// An Enum value from its number, held as the number's invariant text (0 gives "0", not
    /// <see cref="Empty"/>).
    /// </summary>
    public static FieldValue FromEnum(int number) =>
        new(ValueKind.Text, text: number.ToString(CultureInfo.InvariantCulture));

    /// <summary>A Boolean value.</summary>
    public static FieldValue FromBoolean(bool value) => new(ValueKind.Boolean, number: value ? 1 : 0);
}
