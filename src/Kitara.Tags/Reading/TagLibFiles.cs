namespace Kitara.Tags.Reading;

/// <summary>
/// The one place Kitara opens a file with TagLib#. The fork's added formats (TAK, OptimFROG, TTA,
/// AC3, Speex, Ogg FLAC, DSDIFF, <c>.dsd</c>) are not built into TagLib#: they open only after
/// <c>TagLib.AdditionalFormats.Register()</c>, which this class's static constructor calls before
/// its first <see cref="Open"/>. Open every file through here (reads now, writes later) and the
/// order cannot go wrong. Code outside Kitara.Tags that calls <c>TagLib.File.Create</c> itself
/// (test helpers, the AOT check) must call Register first.
/// </summary>
internal static class TagLibFiles
{
    static TagLibFiles() => TagLib.AdditionalFormats.Register();

    /// <summary>Opens the file with the TagLib# class for its type (by extension, or content for <c>.dsd</c>).</summary>
    public static TagLib.File Open(string path) => TagLib.File.Create(path);
}
