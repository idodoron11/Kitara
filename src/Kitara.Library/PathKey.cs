namespace Kitara.Library;

/// <summary>
/// How the Library compares file paths (Library storage model): full paths, ignoring case on Windows
/// and macOS, respecting it on Linux. The <c>path_key</c> column holds a path's key, so uniqueness
/// and lookups follow the same rule.
/// </summary>
internal static class PathKey
{
    private static readonly bool IgnoresCase = !OperatingSystem.IsLinux();

    /// <summary>Compares paths by the rule.</summary>
    public static StringComparer Comparer { get; } = IgnoresCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>The key of a full path: equal keys mean the same file.</summary>
    public static string Of(string fullPath) => IgnoresCase ? fullPath.ToUpperInvariant() : fullPath;
}
