using Kitara.Fields;

namespace Kitara.Tags.Reading;

/// <summary>
/// The <b>Field</b> values read from one tag block (an ID3v2 tag, an APEv2 tag, a Vorbis comment…),
/// before the blocks of a file are merged. Within a block, a field's first value from its primary
/// key wins over aliases (a lower rank wins; equal ranks keep the first). Values that a key maps
/// to but that do not parse, and keys with no mapping, go to the OtherTags entries.
/// </summary>
internal sealed class BlockFields
{
    private readonly Dictionary<FieldCode, (int Rank, FieldValue[] Values)> fields = [];
    private readonly List<(string Key, string Value)> others = [];

    /// <summary>The fields set, in no particular order.</summary>
    public IEnumerable<FieldCode> Codes => fields.Keys;

    /// <summary>The OtherTags entries: tags with no field, as the block names them.</summary>
    public IReadOnlyList<(string Key, string Value)> Others => others;

    public IReadOnlyList<FieldValue> Get(FieldCode code) => fields.TryGetValue(code, out var entry) ? entry.Values : [];

    /// <summary>Sets the field from the values (empty values dropped) unless a value of a lower or equal rank is already set.</summary>
    public void Set(FieldCode code, IEnumerable<FieldValue> values, int rank = 0)
    {
        var kept = values.Where(value => !value.IsEmpty).ToArray();
        if (kept.Length == 0) return;
        if (fields.TryGetValue(code, out var existing) && existing.Rank <= rank) return;
        fields[code] = (rank, kept);
    }

    public void Set(FieldCode code, FieldValue value, int rank = 0) => Set(code, [value], rank);

    /// <summary>Adds an OtherTags entry for each non-empty value (control characters stripped).</summary>
    public void Other(string key, IEnumerable<string?> values)
    {
        foreach (var value in values)
        {
            var text = TagText.Clean(value, multiline: false);
            if (text is not null) others.Add((key, text));
        }
    }

    /// <summary>
    /// Reads <paramref name="values"/> as <paramref name="kind"/> into <paramref name="code"/> (and
    /// <paramref name="second"/> for a number pair such as "7/12"). A <b>Multi-value field</b>'s text
    /// is split into its values first (<see cref="ValueLists"/>). Values that do not parse go to
    /// OtherTags under <paramref name="key"/>.
    /// </summary>
    public void Map(string key, IReadOnlyList<string?> values, ValueKind kind, FieldCode code, FieldCode second = FieldCode.None, int rank = 0)
    {
        values = ValueLists.Split(code, values);
        if (kind == ValueKind.Text)
        {
            Set(code, values.Select(value => FieldValue.FromString(TagText.Clean(value, TagText.IsMultiline(code)))), rank);
            return;
        }

        var parsed = new List<FieldValue>();
        foreach (var raw in values)
        {
            var text = TagText.Clean(raw, multiline: false);
            if (text is null) continue;
            if (kind == ValueKind.NumberPair && TagValues.TryParsePair(text, out var number, out var total))
            {
                if (number is { } n) parsed.Add(FieldValue.FromNumber(n));
                if (total is { } t && second != FieldCode.None) Set(second, FieldValue.FromNumber(t), rank);
                continue;
            }

            FieldValue? value = kind switch
            {
                ValueKind.Number => TagValues.TryParseNumber(text, out var x) ? FieldValue.FromNumber(x) : null,
                ValueKind.Date => TagValues.TryParseDate(text, out var date) ? date : null,
                ValueKind.Boolean => TagValues.TryParseBoolean(text, out var flag) ? FieldValue.FromBoolean(flag) : null,
                ValueKind.Gain => TagValues.TryParseNumber(text, out var gain) ? FieldValue.FromNumber(gain) : null,
                ValueKind.R128Gain => TagValues.TryParseR128(text, out var r128) ? FieldValue.FromNumber(r128) : null,
                ValueKind.Rating100 => Ratings.FromHundred(text) is { } r ? FieldValue.FromRating(r) : null,
                ValueKind.RatingWmp => TagValues.TryParseNumber(text, out var w) && Ratings.FromWmp(w) is { } wr ? FieldValue.FromRating(wr) : null,
                ValueKind.Genre => FieldValue.FromString(TagValues.Genre(text)),
                _ => null,
            };
            if (value is { } v) parsed.Add(v);
            else others.Add((key, text));
        }

        Set(code, parsed, rank);
    }
}

/// <summary>How a tag's text is read into a <b>Field</b>.</summary>
internal enum ValueKind
{
    /// <summary>Text, control characters stripped.</summary>
    Text,

    /// <summary>A number ("120", "120.5").</summary>
    Number,

    /// <summary>"n" or "n/total": the number, and the total into a second field.</summary>
    NumberPair,

    /// <summary>A date: "1966", "1966-05", "1966-05-12", or with a time.</summary>
    Date,

    /// <summary>"1"/"0", "true"/"false", "yes"/"no".</summary>
    Boolean,

    /// <summary>A gain in dB, optionally followed by " dB".</summary>
    Gain,

    /// <summary>An Opus R128 gain (Q7.8 fixed point, relative to -23 LUFS), read as a ReplayGain dB value.</summary>
    R128Gain,

    /// <summary>A rating 0-100 (stars × 20): Vorbis and APE <c>RATING</c>, MP4 <c>rate</c>.</summary>
    Rating100,

    /// <summary>A Windows Media rating 1-99 (<c>WM/SharedUserRating</c>).</summary>
    RatingWmp,

    /// <summary>A genre name, or an ID3v1 genre number.</summary>
    Genre,
}
