namespace Kitara.Platform.Tests;

public sealed class LogFolderTests
{
    [Fact]
    public void Windows_logs_go_under_local_app_data() =>
        Assert.Equal(
            @"C:\Users\owner\AppData\Local\Kitara\Logs",
            LogFolder.Resolve(HostOs.Windows, new LogFolderInputs(
                Home: @"C:\Users\owner",
                LocalAppData: @"C:\Users\owner\AppData\Local",
                XdgStateHome: null)));

    [Fact]
    public void MacOS_logs_go_under_library_logs() =>
        Assert.Equal(
            "/Users/owner/Library/Logs/Kitara",
            LogFolder.Resolve(HostOs.MacOS, new LogFolderInputs(
                Home: "/Users/owner", LocalAppData: null, XdgStateHome: "/ignored/on/macos")));

    [Fact]
    public void Linux_logs_go_under_xdg_state_home_when_it_is_set() =>
        Assert.Equal(
            "/srv/state/kitara/logs",
            LogFolder.Resolve(HostOs.Linux, new LogFolderInputs(
                Home: "/home/owner", LocalAppData: null, XdgStateHome: "/srv/state")));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("relative/state")] // the XDG spec says relative paths are invalid and must be ignored
    public void Linux_logs_default_to_local_state_without_a_usable_xdg_state_home(string? xdgStateHome) =>
        Assert.Equal(
            "/home/owner/.local/state/kitara/logs",
            LogFolder.Resolve(HostOs.Linux, new LogFolderInputs(
                Home: "/home/owner", LocalAppData: null, XdgStateHome: xdgStateHome)));

    [Fact]
    public void The_running_os_resolves_to_its_documented_folder()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string expected;
        if (OperatingSystem.IsWindows())
        {
            expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kitara", "Logs");
        }
        else if (OperatingSystem.IsMacOS())
        {
            expected = Path.Combine(home, "Library", "Logs", "Kitara");
        }
        else
        {
            string? xdg = Environment.GetEnvironmentVariable("XDG_STATE_HOME");
            expected = string.IsNullOrEmpty(xdg) || !xdg.StartsWith('/')
                ? Path.Combine(home, ".local", "state", "kitara", "logs")
                : Path.Combine(xdg, "kitara", "logs");
        }

        Assert.Equal(expected, LogFolder.ForCurrentOs());
    }
}
