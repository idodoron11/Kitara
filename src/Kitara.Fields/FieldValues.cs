namespace Kitara.Fields;

/// <summary>
/// The <b>Field</b> values of one <b>Track</b> or one file's <b>Tags</b>, keyed by <b>Field code</b>.
/// Immutable. Every field holds an ordered list of values: one value for an ordinary field, the
/// whole list for a <b>Multi-value field</b>. A field that is not set reads as
/// <see cref="FieldValue.Empty"/> (or an empty list).
/// </summary>
public sealed class FieldValues
{
    private readonly FieldCode[] codes;
    private readonly FieldValue[][] lists; // one for each of the codes; empty when it is not set

    private FieldValues(FieldCode[] codes, FieldValue[][] lists)
    {
        this.codes = codes;
        this.lists = lists;
    }

    /// <summary>No values.</summary>
    public static FieldValues Empty { get; } = new([], []);

    /// <summary>The fields that hold at least one value, in no particular order.</summary>
    public IEnumerable<FieldCode> Codes => codes.Where((_, i) => lists[i].Length > 0);

    /// <summary>How many fields hold a value.</summary>
    public int Count => lists.Count(list => list.Length > 0);

    /// <summary>The field's first value; <see cref="FieldValue.Empty"/> when it is not set.</summary>
    public FieldValue this[FieldCode code] => ListOf(code) is [var first, ..] ? first : FieldValue.Empty;

    /// <summary>The field's values in order; empty when it is not set.</summary>
    public IReadOnlyList<FieldValue> GetList(FieldCode code) => ListOf(code);

    /// <summary>
    /// The values of many <b>Tracks</b> read with the same fields: they can share
    /// <paramref name="codes"/>, and equal lists. The arrays are kept as they are: do not change them after the call.
    /// </summary>
    /// <param name="codes">The fields, each once.</param>
    /// <param name="lists">The values of each of the fields in order, none of them empty; no values for a field that is not set.</param>
    public static FieldValues FromLists(FieldCode[] codes, FieldValue[][] lists)
    {
        ArgumentNullException.ThrowIfNull(codes);
        ArgumentNullException.ThrowIfNull(lists);
        if (codes.Length != lists.Length) throw new ArgumentException("Each field needs a list.", nameof(lists));
        return new FieldValues(codes, lists);
    }

    private FieldValue[] ListOf(FieldCode code) => Array.IndexOf(codes, code) is >= 0 and var i ? lists[i] : [];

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
        public FieldValues Build() => new([.. values.Keys], [.. values.Values]);
    }
}
