using Avalonia;
using Avalonia.Headless;
using Avalonia.Media;

[assembly: AvaloniaTestApplication(typeof(Kitara.App.Tests.TestAppBuilder))]

namespace Kitara.App.Tests;

/// <summary>
/// Kitara's own App on Avalonia's headless platform, drawing with Skia so frames can be read. The
/// default font is the bundled Inter, so snapshots do not depend on the runner's fonts (the product
/// uses each OS's UI font).
/// </summary>
public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .WithInterFont()
            .With(new FontManagerOptions { DefaultFamilyName = "fonts:Inter#Inter", FontFallbacks = [] });
}
