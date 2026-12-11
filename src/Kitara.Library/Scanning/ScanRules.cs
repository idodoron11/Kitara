namespace Kitara.Library.Scanning;

/// <summary>
/// Which files a <b>Scan</b> takes (LT-16, decision 2): every extension of the supported file list
/// except <c>.cda</c> (CD tracks) and <c>.asx</c> (streams), including types Kitara cannot play yet;
/// never files under 20 KB. Folders are walked recursively.
/// </summary>
internal static class ScanRules
{
    /// <summary>A Scan skips files smaller than this, 20 KB, whatever their extension.</summary>
    public const long MinimumFileSize = 20 * 1024;

    /// <summary>
    /// The scanned extensions with the FileFormat (5) number of a file with that extension: the
    /// supported file list (<c>supported-file-extensions.tsv</c>, extension and codec columns) minus
    /// .cda and .asx.
    /// </summary>
    private static readonly Dictionary<string, int> FileFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        [".mp3"] = 1, [".mp2"] = 1, [".mp1"] = 1, [".mp3pro"] = 0, [".m4a"] = 2, [".m4b"] = 2, [".m4p"] = 2,
        [".aac"] = 2, [".flac"] = 3, [".spx"] = 4, [".ogg"] = 4, [".oga"] = 4, [".opus"] = 15, [".webm"] = 0,
        [".mka"] = 0, [".wv"] = 5, [".tak"] = 7, [".ofr"] = 0, [".ofs"] = 0, [".mpc"] = 8, [".mp+"] = 8,
        [".mpp"] = 8, [".ape"] = 0, [".tta"] = 0, [".ac3"] = 0, [".adx"] = 0, [".wav"] = 9, [".bwf"] = 0,
        [".m2a"] = 0, [".mpa"] = 0, [".mla"] = 0, [".aif"] = 12, [".aiff"] = 12, [".wma"] = 6, [".dsd"] = 17,
        [".dsf"] = 17, [".dff"] = 17, [".mid"] = 0, [".kar"] = 0, [".mo3"] = 0, [".it"] = 0, [".xm"] = 0,
        [".s3m"] = 0, [".mtm"] = 0, [".mod"] = 0, [".umx"] = 0,
    };

    /// <summary>The scanned extensions: the supported file list (<c>supported-file-extensions.tsv</c>) minus .cda and .asx.</summary>
    public static IReadOnlySet<string> Extensions { get; } = new HashSet<string>(FileFormats.Keys, StringComparer.OrdinalIgnoreCase);

    /// <summary>The FileFormat (5) number of a file with this name, by its extension; null for an extension not scanned.</summary>
    public static int? FileFormatOf(string fileName) =>
        FileFormats.TryGetValue(Path.GetExtension(fileName), out var format) ? format : null;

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
