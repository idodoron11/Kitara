namespace Kitara.Fields;

/// <summary>
/// The <b>Field</b> values of one <b>Track</b> or one file's <b>Tags</b>, keyed by <b>Field code</b>.
/// Immutable. Every field holds an ordered list of values: one value for an ordinary field, the
/// whole list for a <b>Multi-value field</b>. A field that is not set reads as
/// <see cref="FieldValue.Empty"/> (or an empty list).
/// </summary>
public sealed class FieldValues
{
    private readonly Dictionary<FieldCode, FieldValue[]> values;

    private FieldValues(Dictionary<FieldCode, FieldValue[]> values) => this.values = values;

    /// <summary>No values.</summary>
    public static FieldValues Empty { get; } = new([]);

    /// <summary>The fields that hold at least one value, in no particular order.</summary>
    public IEnumerable<FieldCode> Codes => values.Keys;

    /// <summary>How many fields hold a value.</summary>
    public int Count => values.Count;

    /// <summary>The field's first value; <see cref="FieldValue.Empty"/> when it is not set.</summary>
    public FieldValue this[FieldCode code] => values.TryGetValue(code, out var list) ? list[0] : FieldValue.Empty;

    /// <summary>The field's values in order; empty when it is not set.</summary>
    public IReadOnlyList<FieldValue> GetList(FieldCode code) =>
        values.TryGetValue(code, out var list) ? list : [];

    /// <summary>Builds a <see cref="FieldValues"/>. Empty values are dropped.</summary>
    public sealed class Builder
    {
        private readonly Dictionary<FieldCode, FieldValue[]> values = [];

        /// <summary>Sets the field to one value, replacing what it held; an empty value clears it.</summary>
        public Builder Set(FieldCode code, FieldValue value) => SetList(code, [value]);

        /// <summary>Sets the field to the list (empty values dropped), replacing what it held; an empty list clears it.</summary>
        public Builder SetList(FieldCode code, IEnumerable<FieldValue> list)
        {
            ArgumentNullException.ThrowIfNull(list);
            var kept = list.Where(value => !value.IsEmpty).ToArray();
            if (kept.Length == 0)
            {
                values.Remove(code);
            }
            else
            {
                values[code] = kept;
            }

            return this;
        }

        /// <summary>The values set so far, as an immutable <see cref="FieldValues"/>.</summary>
        public FieldValues Build() => new(new Dictionary<FieldCode, FieldValue[]>(values));
    }
}
