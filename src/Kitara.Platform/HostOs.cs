namespace Kitara.Platform;

/// <summary>The desktop operating systems Kitara runs on.</summary>
public enum HostOs
{
    Windows,
    MacOS,
    Linux,
}

/// <summary>The machine Kitara is running on. All OS detection goes through here.</summary>
public static class Host
{
    /// <summary>The OS Kitara is running on.</summary>
    public static HostOs Os { get; } =
        OperatingSystem.IsWindows() ? HostOs.Windows
        : OperatingSystem.IsMacOS() ? HostOs.MacOS
        : OperatingSystem.IsLinux() ? HostOs.Linux
        : throw new PlatformNotSupportedException("Kitara runs on Windows, macOS and Linux.");
}
