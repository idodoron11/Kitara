namespace Kitara.Platform.Tests;

/// <summary>Portable mode: a <c>portable</c> marker beside the executable, in a real temporary folder.</summary>
public sealed class KitaraFoldersTests : IDisposable
{
    private readonly string _executableFolder = Path.Combine(Path.GetTempPath(), "kitara-portable-" + Guid.NewGuid().ToString("N"));
    private readonly KitaraFolders _installed = new(Settings: "/home/owner/.config/kitara", Logs: "/home/owner/.local/state/kitara/logs", Library: "/home/owner/.local/share/kitara");

    public KitaraFoldersTests() => Directory.CreateDirectory(_executableFolder);

    public void Dispose() => Directory.Delete(_executableFolder, recursive: true);

    private void PlaceMarker() => File.WriteAllText(Path.Combine(_executableFolder, KitaraFolders.PortableMarkerName), "");

    [Theory]
    [InlineData(HostOs.Windows)]
    [InlineData(HostOs.Linux)]
    public void A_portable_marker_keeps_every_folder_under_data_beside_the_executable(HostOs os)
    {
        PlaceMarker();

        var folders = KitaraFolders.Resolve(os, _executableFolder, _installed);

        string data = Path.Combine(_executableFolder, "Data");
        Assert.Equal(new KitaraFolders(Path.Combine(data, "Settings"), Path.Combine(data, "Logs"), Path.Combine(data, "Library")) { IsPortable = true }, folders);
        Assert.Equal(Path.Combine(data, "Equaliser"), folders.Equaliser);
    }

    [Theory]
    [InlineData(HostOs.Windows)]
    [InlineData(HostOs.Linux)]
    [InlineData(HostOs.MacOS)]
    public void Without_a_marker_the_installed_folders_are_used(HostOs os)
    {
        var folders = KitaraFolders.Resolve(os, _executableFolder, _installed);

        Assert.Equal(_installed, folders);
        Assert.False(folders.IsPortable);
        Assert.Equal(Path.Combine(_installed.Settings, "Equaliser"), folders.Equaliser);
    }

    [Fact]
    public void MacOS_ignores_the_marker()
    {
        PlaceMarker();

        var folders = KitaraFolders.Resolve(HostOs.MacOS, _executableFolder, _installed);

        Assert.Equal(_installed, folders);
        Assert.False(folders.IsPortable);
    }

    [Fact]
    public void A_folder_named_like_the_marker_is_not_a_marker()
    {
        Directory.CreateDirectory(Path.Combine(_executableFolder, KitaraFolders.PortableMarkerName));

        Assert.Equal(_installed, KitaraFolders.Resolve(HostOs.Windows, _executableFolder, _installed));
    }

    [Fact]
    public void The_running_kitara_uses_its_documented_folders_without_a_marker() =>
        Assert.Equal(
            new KitaraFolders(SettingsFolder.ForCurrentOs(), LogFolder.ForCurrentOs(), LibraryFolder.ForCurrentOs()),
            KitaraFolders.ForCurrentOs());
}
