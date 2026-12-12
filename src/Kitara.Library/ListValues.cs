using Kitara.Fields;

namespace Kitara.Library;

/// <summary>
/// How a list of values travels in one <see cref="FieldValue"/>: a <b>Multi-value field</b> (and a
/// <b>Derived field</b> that splits one, such as Artists) reads from the <see cref="TrackList"/> as
/// one text value with its values joined by <see cref="Separator"/> (ADR 0002). Split it with
/// <see cref="Split"/> (or <see cref="TrackList.Values"/>); show it with <see cref="Display(string)"/>.
/// Tags strip control characters, so no single value holds the separator.
/// </summary>
public static class ListValues
{
    /// <summary>The separator between the values of a list in one text value: U+001F (unit separator).</summary>
    public const char Separator = '\u001F';

    /// <summary>What views put between the values of a list they show as one text: "; ".</summary>
    public const string DisplaySeparator = "; ";

    /// <summary>The values in <paramref name="value"/>: its list split apart, the value alone, or none when it is empty.</summary>
    public static IReadOnlyList<FieldValue> Split(FieldValue value) =>
        value.IsEmpty ? []
        : value.Text is { } text && text.Contains(Separator, StringComparison.Ordinal) ? [.. text.Split(Separator).Select(FieldValue.FromString)]
        : [value];

    /// <summary>One text value holding <paramref name="values"/> (text values) joined by <see cref="Separator"/>.</summary>
    public static FieldValue Join(IReadOnlyList<FieldValue> values) =>
        values.Count == 1 ? values[0] : FieldValue.FromString(string.Join(Separator, values.Select(value => value.Text)));

    /// <summary>A list's text as views show it: its values joined by <see cref="DisplaySeparator"/>.</summary>
    public static string Display(string text) => text.Replace(Separator.ToString(), DisplaySeparator, StringComparison.Ordinal);

    /// <summary>Texts joined by <see cref="DisplaySeparator"/>, as views show a list; null when there are none.</summary>
    public static string? Display(IEnumerable<string?> texts)
    {
        var joined = string.Join(DisplaySeparator, texts);
        return joined.Length == 0 ? null : joined;
    }
}
