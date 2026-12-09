namespace Kitara.Fields;

/// <summary>
/// The data type of a <b>Field</b> (LT-07). It decides how values sort and compare
/// (<see cref="FieldValueComparer"/>). The numbers match the reference type list.
/// </summary>
public enum FieldDataType
{
    None = 0,
    String = 1,
    Date = 2,
    Time = 3,
    Enum = 4,
    Number = 5,
    Rating = 6,
    Boolean = 7,
    Url = 8,
    Constant = 16,
}
