using Avalonia;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Fonts;

[assembly: AvaloniaTestApplication(typeof(Kitara.App.Tests.TestAppBuilder))]

namespace Kitara.App.Tests;

/// <summary>
/// Kitara's own App on Avalonia's headless platform, drawing with Skia so frames can be read. The
/// default font is the bundled Inter, so snapshots do not depend on the runner's fonts (the product
/// uses each OS's UI font). The only fallback is a bundled Hebrew font (Fonts/ORIGIN.txt), for the
/// track list's Hebrew text tests.
/// </summary>
public static class TestAppBuilder
{
    /// <summary>The bundled fallback font for Hebrew.</summary>
    public static FontFamily HebrewFallback { get; } = new("fonts:KitaraTests#Noto Sans Hebrew");

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .WithInterFont()
            .ConfigureFonts(fonts => fonts.AddFontCollection(
                new EmbeddedFontCollection(new Uri("fonts:KitaraTests"), new Uri("avares://Kitara.App.Tests/Fonts"))))
            .With(new FontManagerOptions
            {
                DefaultFamilyName = "fonts:Inter#Inter",
                FontFallbacks = [new FontFallback { FontFamily = HebrewFallback }],
            });
}
