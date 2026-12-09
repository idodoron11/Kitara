namespace Kitara.Platform.Tests;

public sealed class LibraryFolderTests
{
    [Fact]
    public void Windows_keeps_the_library_in_the_music_folder() =>
        Assert.Equal(
            @"C:\Users\owner\Music\Kitara",
            LibraryFolder.Resolve(HostOs.Windows, new LibraryFolderInputs(
                Home: @"C:\Users\owner", MusicFolder: @"C:\Users\owner\Music", XdgDataHome: null)));

    [Fact]
    public void Windows_falls_back_to_home_music_without_a_known_music_folder() =>
        Assert.Equal(
            @"C:\Users\owner\Music\Kitara",
            LibraryFolder.Resolve(HostOs.Windows, new LibraryFolderInputs(
                Home: @"C:\Users\owner", MusicFolder: "", XdgDataHome: null)));

    [Fact]
    public void MacOS_keeps_the_library_in_the_music_folder() =>
        Assert.Equal(
            "/Users/owner/Music/Kitara",
            LibraryFolder.Resolve(HostOs.MacOS, new LibraryFolderInputs(
                Home: "/Users/owner", MusicFolder: "/Users/owner/Music", XdgDataHome: "/ignored/on/macos")));

    [Fact]
    public void Linux_keeps_the_library_under_xdg_data_home_when_it_is_set() =>
        Assert.Equal(
            "/srv/data/kitara",
            LibraryFolder.Resolve(HostOs.Linux, new LibraryFolderInputs(
                Home: "/home/owner", MusicFolder: "/home/owner/Music", XdgDataHome: "/srv/data")));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("relative/data")] // the XDG spec says relative paths are invalid and must be ignored
    public void Linux_defaults_to_local_share_without_a_usable_xdg_data_home(string? xdgDataHome) =>
        Assert.Equal(
            "/home/owner/.local/share/kitara",
            LibraryFolder.Resolve(HostOs.Linux, new LibraryFolderInputs(
                Home: "/home/owner", MusicFolder: "/home/owner/Music", XdgDataHome: xdgDataHome)));

    [Fact]
    public void The_running_os_resolves_to_its_documented_folder()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string music = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
        string expected;
        if (OperatingSystem.IsLinux())
        {
            string? xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            expected = string.IsNullOrEmpty(xdg) || !xdg.StartsWith('/')
                ? Path.Combine(home, ".local", "share", "kitara")
                : Path.Combine(xdg, "kitara");
        }
        else
        {
            expected = Path.Combine(string.IsNullOrEmpty(music) ? Path.Combine(home, "Music") : music, "Kitara");
        }

        Assert.Equal(expected, LibraryFolder.ForCurrentOs());
    }
}
