namespace Kitara.Platform.Tests;

public sealed class SettingsFolderTests
{
    [Fact]
    public void Windows_settings_go_under_roaming_app_data() =>
        Assert.Equal(
            @"C:\Users\owner\AppData\Roaming\Kitara",
            SettingsFolder.Resolve(HostOs.Windows, new SettingsFolderInputs(
                Home: @"C:\Users\owner", AppData: @"C:\Users\owner\AppData\Roaming", XdgConfigHome: null)));

    [Fact]
    public void Windows_settings_default_to_roaming_under_home_when_the_os_names_no_app_data() =>
        Assert.Equal(
            @"C:\Users\owner\AppData\Roaming\Kitara",
            SettingsFolder.Resolve(HostOs.Windows, new SettingsFolderInputs(
                Home: @"C:\Users\owner", AppData: "", XdgConfigHome: null)));

    [Fact]
    public void MacOS_settings_go_under_application_support() =>
        Assert.Equal(
            "/Users/owner/Library/Application Support/Kitara",
            SettingsFolder.Resolve(HostOs.MacOS, new SettingsFolderInputs(
                Home: "/Users/owner", AppData: "/ignored/on/macos", XdgConfigHome: "/ignored/on/macos")));

    [Fact]
    public void Linux_settings_go_under_xdg_config_home_when_it_is_set() =>
        Assert.Equal(
            "/srv/config/kitara",
            SettingsFolder.Resolve(HostOs.Linux, new SettingsFolderInputs(
                Home: "/home/owner", AppData: "", XdgConfigHome: "/srv/config")));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("relative/config")] // the XDG spec says relative paths are invalid and must be ignored
    public void Linux_settings_default_to_dot_config_without_a_usable_xdg_config_home(string? xdgConfigHome) =>
        Assert.Equal(
            "/home/owner/.config/kitara",
            SettingsFolder.Resolve(HostOs.Linux, new SettingsFolderInputs(
                Home: "/home/owner", AppData: "", XdgConfigHome: xdgConfigHome)));

    [Fact]
    public void The_running_os_resolves_to_a_full_path_ending_in_kitara()
    {
        string folder = SettingsFolder.ForCurrentOs();

        Assert.True(Path.IsPathFullyQualified(folder));
        Assert.Equal(Host.Os == HostOs.Linux ? "kitara" : "Kitara", Path.GetFileName(folder));
    }
}
