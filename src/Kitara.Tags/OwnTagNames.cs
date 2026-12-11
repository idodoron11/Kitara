namespace Kitara.Tags;

/// <summary>
/// The names Kitara gives its own tags in formats where each player marks its tags with its name.
/// The readers prefer these tags; the writer uses the same names.
/// </summary>
internal static class OwnTagNames
{
    /// <summary>The owner of Kitara's POPM (popularimeter) rating frame in ID3v2.</summary>
    public const string PopmOwner = "Kitara";

    /// <summary>The prefix of Kitara's custom WMA attributes, as in <c>kitara/OCCASION</c>.</summary>
    public const string WmaPrefix = "kitara/";
}
