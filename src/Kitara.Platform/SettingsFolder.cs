namespace Kitara.Platform;

/// <summary>What the settings folder depends on, read from the user's environment.</summary>
/// <param name="Home">The user's home folder.</param>
/// <param name="AppData">Windows: the roaming application data folder (<c>%APPDATA%</c>), or "" when the OS names none.</param>
/// <param name="XdgConfigHome">Linux only: the value of <c>XDG_CONFIG_HOME</c>, or null when unset.</param>
public sealed record SettingsFolderInputs(string Home, string AppData, string? XdgConfigHome);

/// <summary>
/// The folder that holds the <b>Preferences</b> and <b>UI state</b> files, one documented folder per
/// OS: Windows <c>%APPDATA%\Kitara</c>, macOS <c>~/Library/Application Support/Kitara</c>, Linux
/// <c>$XDG_CONFIG_HOME/kitara</c> (default <c>~/.config/kitara</c>). <see cref="KitaraFolders"/> adds portable mode.
/// </summary>
public static class SettingsFolder
{
    /// <summary>The settings folder for the OS Kitara is running on.</summary>
    public static string ForCurrentOs() =>
        Resolve(Host.Os, new SettingsFolderInputs(
            Home: Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            AppData: Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            XdgConfigHome: Environment.GetEnvironmentVariable("XDG_CONFIG_HOME")));

    /// <summary>The settings folder for <paramref name="os"/>, given that user's folders.</summary>
    public static string Resolve(HostOs os, SettingsFolderInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        return os switch
        {
            HostOs.Windows => OsPath.Join('\\', inputs.AppData.Length > 0 ? inputs.AppData : OsPath.Join('\\', inputs.Home, "AppData", "Roaming"), "Kitara"),
            HostOs.MacOS => OsPath.Join('/', inputs.Home, "Library", "Application Support", "Kitara"),
            HostOs.Linux => OsPath.Join('/', OsPath.XdgValue(inputs.XdgConfigHome) ?? OsPath.Join('/', inputs.Home, ".config"), "kitara"),
            _ => throw new ArgumentOutOfRangeException(nameof(os), os, "Unknown OS."),
        };
    }
}
