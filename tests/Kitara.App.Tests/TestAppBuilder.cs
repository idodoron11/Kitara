using Avalonia;
using Avalonia.Headless;

[assembly: AvaloniaTestApplication(typeof(Kitara.App.Tests.TestAppBuilder))]

namespace Kitara.App.Tests;

/// <summary>Kitara's own App on Avalonia's headless platform, drawing with Skia so frames can be read.</summary>
public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
