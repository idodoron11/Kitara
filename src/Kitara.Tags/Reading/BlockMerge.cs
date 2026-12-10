using Kitara.Fields;

namespace Kitara.Tags.Reading;

/// <summary>Merges a file's tag blocks into its <b>Field</b> values.</summary>
internal static class BlockMerge
{
    /// <summary>
    /// Each field comes from the most preferred block that holds it (ID3v2 > APEv2 > ID3v1, LT-25);
    /// a field that is not a <b>Multi-value field</b> keeps only its first value. OtherTags holds
    /// every block's unmapped tags, one <c>KEY=value</c> line each (the first block's entry wins
    /// when two blocks hold the same key and value).
    /// </summary>
    public static FieldValues Merge(IReadOnlyList<BlockFields> blocks)
    {
        var result = new FieldValues.Builder();
        var set = new HashSet<FieldCode>();
        foreach (var block in blocks)
        {
            foreach (var code in block.Codes)
            {
                if (!set.Add(code)) continue;
                var values = block.Get(code);
                result.SetList(code, FieldRegistry.Get(code).IsMultiValue ? values : values.Take(1));
            }
        }

        var others = blocks.SelectMany(block => block.Others).Select(entry => $"{entry.Key}={entry.Value}").Distinct().ToList();
        if (others.Count > 0 && !set.Contains(FieldCode.OtherTags))
        {
            result.Set(FieldCode.OtherTags, FieldValue.FromString(string.Join('\n', others)));
        }

        return result.Build();
    }
}
