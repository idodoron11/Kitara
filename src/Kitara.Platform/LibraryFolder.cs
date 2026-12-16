namespace Kitara.Platform;

/// <summary>What the default <b>Library</b> folder depends on, read from the user's environment.</summary>
/// <param name="Home">The user's home folder.</param>
/// <param name="MusicFolder">Windows and macOS: the user's Music folder, or "" when the OS names none.</param>
/// <param name="XdgDataHome">Linux only: the value of <c>XDG_DATA_HOME</c>, or null when unset.</param>
public sealed record LibraryFolderInputs(string Home, string MusicFolder, string? XdgDataHome);

/// <summary>
/// The folder of the default <b>Library</b>, one documented folder per OS: Windows and macOS
/// the user's Music folder plus <c>Kitara</c>; Linux <c>$XDG_DATA_HOME/kitara</c> (default
/// <c>~/.local/share/kitara</c>). <see cref="KitaraFolders"/> adds portable mode.
/// </summary>
public static class LibraryFolder
{
    /// <summary>The default Library folder for the OS Kitara is running on.</summary>
    public static string ForCurrentOs() =>
        Resolve(Host.Os, new LibraryFolderInputs(
            Home: Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            MusicFolder: Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            XdgDataHome: Environment.GetEnvironmentVariable("XDG_DATA_HOME")));

    /// <summary>The default Library folder for <paramref name="os"/>, given that user's folders.</summary>
    public static string Resolve(HostOs os, LibraryFolderInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        return os switch
        {
            HostOs.Windows => OsPath.Join('\\', MusicFolder(inputs, '\\'), "Kitara"),
            HostOs.MacOS => OsPath.Join('/', MusicFolder(inputs, '/'), "Kitara"),
            HostOs.Linux => OsPath.Join('/', OsPath.XdgValue(inputs.XdgDataHome) ?? OsPath.Join('/', inputs.Home, ".local", "share"), "kitara"),
            _ => throw new ArgumentOutOfRangeException(nameof(os), os, "Unknown OS."),
        };
    }

    private static string MusicFolder(LibraryFolderInputs inputs, char separator) =>
        inputs.MusicFolder.Length > 0 ? inputs.MusicFolder : OsPath.Join(separator, inputs.Home, "Music");
}
