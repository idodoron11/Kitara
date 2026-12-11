namespace Kitara.Audio;

/// <summary>
/// The files Kitara offers to open: the file dialog's filter and the files a drop accepts. One list,
/// so widening the formats changes every way of opening at once.
/// </summary>
public static class SupportedFiles
{
    // The extensions Kitara plays since milestone 01. Left for their milestones: .cda (CD), .asx
    // (playlists), MIDI/karaoke/tracker modules and DSD; .ofr/.ofs (OptimFROG) are not decided
    // yet. .m4p is listed for parity: opening one gives the protected-file error.
    private static readonly string[] All =
    [
        ".mp3", ".mp2", ".mp1", ".mp3pro", ".mpa", ".m2a",
        ".m4a", ".m4b", ".m4p", ".aac",
        ".flac", ".spx", ".ogg", ".oga", ".opus", ".webm", ".mka",
        ".wv", ".tak", ".mpc", ".mp+", ".mpp", ".ape", ".tta", ".mla",
        ".ac3", ".adx", ".wav", ".bwf", ".aif", ".aiff", ".wma",
    ];

    private static readonly HashSet<string> Lookup = new(All, StringComparer.OrdinalIgnoreCase);

    /// <summary>The supported extensions, lowercase with the leading dot (".flac").</summary>
    public static IReadOnlyList<string> Extensions { get; } = Array.AsReadOnly(All);

    /// <summary>Whether the file's extension is supported, ignoring case. It does not look at the disk.</summary>
    public static bool IsSupported(string path) => Lookup.Contains(Path.GetExtension(path));
}
