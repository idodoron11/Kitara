using System.Xml.Linq;
using Avalonia.Headless.XUnit;
using Avalonia.Platform;

namespace Kitara.App.Tests.Frame;

/// <summary>What keeps Kitara sharp at any scaling: it declares per-monitor scaling to Windows, and it draws every icon from vectors.</summary>
public sealed class HighDpiTests
{
    private static readonly string[] RasterExtensions = [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".ico", ".tif", ".tiff", ".webp"];

    [Fact]
    public void Windows_scales_kitara_per_monitor_rather_than_stretching_its_pixels()
    {
        var manifest = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Frame", "ProductManifest", "app.manifest"));

        var awareness = manifest.Descendants().Single(e => e.Name.LocalName == "dpiAwareness");
        Assert.Equal("http://schemas.microsoft.com/SMI/2016/WindowsSettings", awareness.Name.NamespaceName);
        Assert.Equal("PerMonitorV2", awareness.Value.Trim());
        // Windows versions before PerMonitorV2 read the older setting: per monitor too.
        Assert.Equal("true/pm", manifest.Descendants().Single(e => e.Name.LocalName == "dpiAware").Value.Trim());
    }

    [AvaloniaFact]
    public void Kitara_ships_no_raster_images_so_every_icon_is_drawn_from_vectors()
    {
        var assets = AssetLoader.GetAssets(new Uri("avares://Kitara/"), null).Select(u => u.AbsolutePath).ToList();
        var resources = typeof(App).Assembly.GetManifestResourceNames();

        Assert.NotEmpty(assets);
        Assert.DoesNotContain(assets.Concat(resources), name => RasterExtensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase));
    }
}
