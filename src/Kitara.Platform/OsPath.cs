namespace Kitara.Platform;

/// <summary>Path helpers that work for every OS on every runner.</summary>
internal static class OsPath
{
    /// <summary>
    /// Joins with the target OS's separator, so every OS's folder resolves the same on every runner.
    /// </summary>
    public static string Join(char separator, string first, params string[] rest)
    {
        string path = first.TrimEnd('/', '\\');
        foreach (string part in rest)
        {
            path += separator + part;
        }

        return path;
    }

    /// <summary>
    /// The value of an XDG Base Directory variable, or null when it is unset, empty or relative
    /// (the XDG spec says such values are invalid and must be ignored).
    /// </summary>
    public static string? XdgValue(string? value) =>
        value is { Length: > 0 } xdg && xdg.StartsWith('/') ? xdg : null;
}
