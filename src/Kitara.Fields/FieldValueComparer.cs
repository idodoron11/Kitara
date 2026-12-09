using System.Globalization;

namespace Kitara.Fields;

/// <summary>
/// Orders <see cref="FieldValue"/>s by a field's data type (LT-07), so sorting and filtering share
/// one rule: String, Enum and Url as culture-aware text ignoring case, Number numerically, Date and
/// Time chronologically, Rating by stars, Boolean false before true. <see cref="FieldValue.Empty"/>
/// sorts first.
/// </summary>
public sealed class FieldValueComparer : IComparer<FieldValue>
{
    private readonly FieldDataType dataType;
    private readonly FieldValue.ValueKind kind;
    private readonly StringComparer text;

    private FieldValueComparer(FieldDataType dataType, FieldValue.ValueKind kind, StringComparer text)
    {
        this.dataType = dataType;
        this.kind = kind;
        this.text = text;
    }

    /// <summary>The comparer for values of the given data type; text compares in the given culture.</summary>
    public static FieldValueComparer For(FieldDataType dataType, CultureInfo culture) =>
        new(dataType, KindOf(dataType), StringComparer.Create(culture, CompareOptions.IgnoreCase));

    /// <inheritdoc />
    /// <exception cref="ArgumentException">A value is not of this comparer's data type.</exception>
    public int Compare(FieldValue x, FieldValue y)
    {
        Check(x, nameof(x));
        Check(y, nameof(y));
        if (x.IsEmpty || y.IsEmpty)
        {
            return y.IsEmpty.CompareTo(x.IsEmpty);
        }

        return kind switch
        {
            FieldValue.ValueKind.Text => text.Compare(x.Text, y.Text),
            FieldValue.ValueKind.Date => CompareDates(x, y),
            FieldValue.ValueKind.Time => x.RawTime.CompareTo(y.RawTime),
            _ => x.RawNumber.CompareTo(y.RawNumber), // Number, Rating, Boolean
        };
    }

    // None and Constant fields hold no values, so only Empty is accepted for them.
    private static FieldValue.ValueKind KindOf(FieldDataType dataType) => dataType switch
    {
        FieldDataType.String or FieldDataType.Enum or FieldDataType.Url => FieldValue.ValueKind.Text,
        FieldDataType.Number => FieldValue.ValueKind.Number,
        FieldDataType.Date => FieldValue.ValueKind.Date,
        FieldDataType.Time => FieldValue.ValueKind.Time,
        FieldDataType.Rating => FieldValue.ValueKind.Rating,
        FieldDataType.Boolean => FieldValue.ValueKind.Boolean,
        _ => FieldValue.ValueKind.Empty,
    };

    // Chronological; at the same instant the less precise value ("2001") sorts before the fuller
    // dates it contains ("2001-01-01").
    private static int CompareDates(FieldValue x, FieldValue y)
    {
        var byDate = x.RawDate.CompareTo(y.RawDate);
        return byDate != 0 ? byDate : x.DatePrecision.CompareTo(y.DatePrecision);
    }

    private void Check(FieldValue value, string paramName)
    {
        if (!value.IsEmpty && value.Kind != kind)
        {
            throw new ArgumentException($"A {value.Kind} value cannot be compared as {dataType}.", paramName);
        }
    }
}
