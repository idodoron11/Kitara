namespace Kitara.Platform;

/// <summary>
/// The folders Kitara keeps its data in: the settings folder (the <b>Preferences</b> and <b>UI
/// state</b> files), the log folder and the default <b>Library</b> folder. Installed, they are each
/// OS's documented folders (<see cref="SettingsFolder"/>, <see cref="LogFolder"/>,
/// <see cref="LibraryFolder"/>), with the user's <b>Equaliser presets</b> in the settings folder. In <b>Portable mode</b> (Windows and Linux only), a file named
/// <see cref="PortableMarkerName"/> beside the executable puts them all under a <c>Data</c>
/// folder beside it: <c>Data/Settings</c>, <c>Data/Logs</c>, <c>Data/Library</c> and <c>Data/Equaliser</c>. macOS ignores
/// the marker, because an app bundle is signed and is not written to.
/// </summary>
/// <param name="Settings">The folder of the settings files.</param>
/// <param name="Logs">The folder of the daily log files.</param>
/// <param name="Library">The default Library's folder.</param>
public sealed record KitaraFolders(string Settings, string Logs, string Library)
{
    /// <summary>The name of the marker file that turns portable mode on.</summary>
    public const string PortableMarkerName = "portable";

    /// <summary>The folder beside the executable that holds everything in portable mode.</summary>
    public const string DataFolderName = "Data";

    /// <summary>Whether these are portable mode's folders.</summary>
    public bool IsPortable { get; init; }

    /// <summary>
    /// The folder of the user's own <b>Equaliser presets</b>: <c>Equaliser</c> in the settings folder, or in portable
    /// mode in the <c>Data</c> folder. It is there once Kitara has saved a preset, or the user has made it.
    /// </summary>
    public string Equaliser => Path.Combine(IsPortable ? Path.GetDirectoryName(Settings)! : Settings, "Equaliser");

    /// <summary>The folders of the running Kitara: portable beside its executable, else installed.</summary>
    public static KitaraFolders ForCurrentOs() =>
        Resolve(Host.Os, AppContext.BaseDirectory, new KitaraFolders(SettingsFolder.ForCurrentOs(), LogFolder.ForCurrentOs(), LibraryFolder.ForCurrentOs()));

    /// <summary>
    /// The folders for a Kitara on <paramref name="os"/> whose executable is in
    /// <paramref name="executableFolder"/>: portable mode's when the marker is there and the OS
    /// allows it, else <paramref name="installed"/>.
    /// </summary>
    public static KitaraFolders Resolve(HostOs os, string executableFolder, KitaraFolders installed)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executableFolder);
        ArgumentNullException.ThrowIfNull(installed);
        if (os == HostOs.MacOS || !File.Exists(Path.Combine(executableFolder, PortableMarkerName))) return installed;
        string data = Path.Combine(executableFolder, DataFolderName);
        return new KitaraFolders(Path.Combine(data, "Settings"), Path.Combine(data, "Logs"), Path.Combine(data, "Library")) { IsPortable = true };
    }
}
