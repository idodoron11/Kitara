namespace Kitara.Audio;

/// <summary>
/// The files Kitara offers to open: the file dialog's filter and the files a drop accepts. One list,
/// so widening the formats (PB-01) changes every way of opening at once.
/// </summary>
public static class SupportedFiles
{
    // PB-01's extensions placed in milestone 01. Left for their milestones: .cda (CD), .asx (playlists),
    // MIDI/karaoke/tracker modules (PB-31), DSD, and .ofr/.ofs (PB-01 open questions). .m4p is listed
    // because MusicBee lists it: opening one gives the protected-file error.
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
