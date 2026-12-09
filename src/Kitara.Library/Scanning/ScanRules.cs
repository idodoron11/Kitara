namespace Kitara.Library.Scanning;

/// <summary>
/// Which files a <b>Scan</b> takes (LT-16, decision 2): every extension of the supported file list
/// except <c>.cda</c> (CD tracks) and <c>.asx</c> (streams), including types Kitara cannot play yet;
/// never files under 20 KB. Folders are walked recursively.
/// </summary>
internal static class ScanRules
{
    /// <summary>Files smaller than this are skipped (MusicBee's <c>OrganisationIgnoreSmallFileSize</c>, 20 KB).</summary>
    public const long MinimumFileSize = 20 * 1024;

    /// <summary>The scanned extensions: the supported file list (<c>supported-file-extensions.tsv</c>) minus .cda and .asx.</summary>
    public static IReadOnlySet<string> Extensions { get; } = new HashSet<string>(
        [
            ".mp3", ".mp2", ".mp1", ".mp3pro", ".m4a", ".m4b", ".m4p", ".aac", ".flac", ".spx", ".ogg",
            ".oga", ".opus", ".webm", ".mka", ".wv", ".tak", ".ofr", ".ofs", ".mpc", ".mp+", ".mpp", ".ape",
            ".tta", ".ac3", ".adx", ".wav", ".bwf", ".m2a", ".mpa", ".mla", ".aif", ".aiff", ".wma", ".dsd",
            ".dsf", ".dff", ".mid", ".kar", ".mo3", ".it", ".xm", ".s3m", ".mtm", ".mod", ".umx",
        ],
        StringComparer.OrdinalIgnoreCase);

    private static readonly EnumerationOptions Recursive = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.System,
    };

    /// <summary>The qualifying files under the folders and among the files, as full paths, each once.</summary>
    public static IReadOnlyList<FileInfo> Collect(IEnumerable<string> paths)
    {
        var seen = new HashSet<string>(PathKey.Comparer);
        var files = new List<FileInfo>();
        foreach (var path in paths)
        {
            var candidates = Directory.Exists(path)
                ? new DirectoryInfo(path).EnumerateFiles("*", Recursive)
                : File.Exists(path) ? [new FileInfo(path)] : [];
            foreach (var file in candidates)
            {
                if (Qualifies(file) && seen.Add(file.FullName)) files.Add(file);
            }
        }

        return files;
    }

    private static bool Qualifies(FileInfo file) =>
        Extensions.Contains(file.Extension) && file.Length >= MinimumFileSize;
}
