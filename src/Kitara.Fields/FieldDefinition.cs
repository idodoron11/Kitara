namespace Kitara.Fields;

/// <summary>One entry of the <see cref="FieldRegistry"/>.</summary>
/// <param name="Code">The permanent <b>Field code</b>.</param>
/// <param name="Name">The field's identifier, as in the reference field list.</param>
/// <param name="StorageClass">Where the value lives.</param>
/// <param name="DataType">How values sort and compare.</param>
/// <param name="IsMultiValue">Whether the field is a <b>Multi-value field</b>.</param>
/// <param name="OwningMilestone">
/// For a <b>Derived field</b> that Kitara does not compute yet, the milestone that will compute it;
/// such a field reads as empty until then. Null for every other field.
/// </param>
public sealed record FieldDefinition(
    FieldCode Code,
    string Name,
    StorageClass StorageClass,
    FieldDataType DataType,
    bool IsMultiValue,
    int? OwningMilestone)
{
    /// <summary>Whether this is a <b>Derived field</b> that Kitara computes now.</summary>
    public bool IsComputed => StorageClass == StorageClass.Derived && OwningMilestone is null;
}
