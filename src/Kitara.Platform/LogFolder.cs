namespace Kitara.Platform;

/// <summary>
/// What the log folder depends on, read from the user's environment.
/// </summary>
/// <param name="Home">The user's home folder.</param>
/// <param name="LocalAppData">Windows only: the local application data folder (<c>%LOCALAPPDATA%</c>).</param>
/// <param name="XdgStateHome">Linux only: the value of <c>XDG_STATE_HOME</c>, or null when unset.</param>
public sealed record LogFolderInputs(string Home, string? LocalAppData, string? XdgStateHome);

/// <summary>
/// The folder Kitara writes its daily log files to, one documented folder per OS:
/// Windows <c>%LOCALAPPDATA%\Kitara\Logs</c>, macOS <c>~/Library/Logs/Kitara</c>,
/// Linux <c>$XDG_STATE_HOME/kitara/logs</c> (default <c>~/.local/state/kitara/logs</c>).
/// </summary>
public static class LogFolder
{
    /// <summary>The log folder for the OS Kitara is running on.</summary>
    public static string ForCurrentOs() =>
        Resolve(CurrentOs(), new LogFolderInputs(
            Home: Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            LocalAppData: Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            XdgStateHome: Environment.GetEnvironmentVariable("XDG_STATE_HOME")));

    /// <summary>The log folder for <paramref name="os"/>, given that user's folders.</summary>
    public static string Resolve(HostOs os, LogFolderInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        return os switch
        {
            HostOs.Windows => Join('\\', inputs.LocalAppData ?? Join('\\', inputs.Home, "AppData", "Local"), "Kitara", "Logs"),
            HostOs.MacOS => Join('/', inputs.Home, "Library", "Logs", "Kitara"),
            HostOs.Linux => Join('/', LinuxStateHome(inputs), "kitara", "logs"),
            _ => throw new ArgumentOutOfRangeException(nameof(os), os, "Unknown OS."),
        };
    }

    /// <summary>The OS Kitara is running on.</summary>
    public static HostOs CurrentOs() =>
        OperatingSystem.IsWindows() ? HostOs.Windows
        : OperatingSystem.IsMacOS() ? HostOs.MacOS
        : OperatingSystem.IsLinux() ? HostOs.Linux
        : throw new PlatformNotSupportedException("Kitara runs on Windows, macOS and Linux.");

    // The XDG Base Directory spec: an unset, empty or relative XDG_STATE_HOME is ignored.
    private static string LinuxStateHome(LogFolderInputs inputs) =>
        inputs.XdgStateHome is { Length: > 0 } xdg && xdg.StartsWith('/')
            ? xdg
            : Join('/', inputs.Home, ".local", "state");

    // Joins with the target OS's separator, so every OS's folder resolves the same on every runner.
    private static string Join(char separator, string first, params string[] rest)
    {
        string path = first.TrimEnd('/', '\\');
        foreach (string part in rest)
        {
            path += separator + part;
        }

        return path;
    }
}
