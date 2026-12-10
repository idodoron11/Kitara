using Kitara.Library.Scanning;

namespace Kitara.Library;

/// <summary>Which files a <b>Scan</b> takes, for callers outside the Library (the add-files picker's filter).</summary>
public static class ScannedFiles
{
    /// <summary>The extensions a Scan takes (with the dot, case-insensitive): the supported file list minus .cda and .asx.</summary>
    public static IReadOnlySet<string> Extensions => ScanRules.Extensions;
}
