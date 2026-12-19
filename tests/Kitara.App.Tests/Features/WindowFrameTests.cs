using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.App.Frame;
using Kitara.Platform;

namespace Kitara.App.Tests.Features;

/// <summary>The window frame per OS, headless.</summary>
public sealed class WindowFrameTests
{
    private static T? Part<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().SingleOrDefault(c => c.Name == name);

    private static MainWindow Show(HostOs os)
    {
        var window = new MainWindow { HostOs = os };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    [AvaloniaTheory]
    [InlineData(HostOs.Windows)]
    [InlineData(HostOs.MacOS)]
    [InlineData(HostOs.Linux)]
    public void The_window_is_always_dark_and_its_content_sits_in_a_Kitara_Light_scope(HostOs os)
    {
        var window = Show(os);

        Assert.Equal(ThemeVariant.Dark, window.ActualThemeVariant);
        var scope = Part<ThemeVariantScope>(window, "ContentScope")!;
        Assert.Equal(ThemeVariant.Light, scope.ActualThemeVariant);
        Assert.Equal(ThemeVariant.Light, Part<Control>(window, "ContentArea")!.ActualThemeVariant);
        window.Close();
    }

    [AvaloniaFact]
    public void On_Windows_the_client_area_is_extended_and_the_header_bar_is_the_caption_row_with_the_menu_button_at_its_left()
    {
        var window = Show(HostOs.Windows);

        Assert.True(window.ExtendClientAreaToDecorationsHint);
        var caption = Part<HeaderBar>(window, "HeaderBar");
        Assert.NotNull(caption);
        Assert.True(caption.IsEffectivelyVisible);
        Assert.True(caption.Bounds.Height > 0);
        Assert.Equal(0, caption.TranslatePoint(default, window)!.Value.Y);
        var menuButton = Part<Button>(window, "MenuButton")!;
        Assert.Contains(caption, menuButton.GetVisualAncestors());
        Assert.Equal(0, menuButton.TranslatePoint(default, caption)!.Value.X);
        window.Close();
    }

    [AvaloniaFact]
    public void The_menu_glyph_starts_9_px_from_the_caption_rows_left_edge_at_20_px_icons()
    {
        var window = Show(HostOs.Windows);
        var caption = Part<HeaderBar>(window, "HeaderBar")!;
        var icon = Part<Button>(window, "MenuButton")!.GetVisualDescendants().OfType<Kitara.App.Controls.Icon>().Single();
        Assert.Equal(20, icon.Bounds.Width);

        double glyphLeft = icon.TranslatePoint(default, caption)!.Value.X
            + icon.Data!.Bounds.Left * icon.Bounds.Width / Kitara.App.Controls.Icon.DesignSize;

        Assert.Equal(9, glyphLeft);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(HostOs.Windows)]
    [InlineData(HostOs.Linux)]
    public void The_title_button_sits_right_of_the_menu_button_with_its_text_about_43_px_from_the_left_edge(HostOs os)
    {
        // The reference's factory caption at 96 DPI: three bars, then the app's name starting at about x 43, then its down arrow.
        var window = Show(os);
        var caption = Part<HeaderBar>(window, "HeaderBar")!;
        var menuButton = Part<Button>(window, "MenuButton")!;
        var titleButton = Part<Button>(window, "TitleButton")!;
        var text = titleButton.GetVisualDescendants().OfType<TextBlock>().Single();
        var arrow = titleButton.GetVisualDescendants().OfType<Kitara.App.Controls.Icon>().Single();

        Assert.Equal(menuButton.TranslatePoint(new Point(menuButton.Bounds.Width, 0), caption)!.Value.X, titleButton.TranslatePoint(default, caption)!.Value.X);
        Assert.InRange(text.TranslatePoint(default, caption)!.Value.X, 41, 45);
        Assert.True(arrow.TranslatePoint(default, caption)!.Value.X >= text.TranslatePoint(new Point(text.Bounds.Width, 0), caption)!.Value.X);
        Assert.True(Part<StackPanel>(window, "HeaderButtons")!.TranslatePoint(default, caption)!.Value.X >= titleButton.TranslatePoint(new Point(titleButton.Bounds.Width, 0), caption)!.Value.X);
        window.Close();
    }

    [AvaloniaFact]
    public void On_macOS_the_native_decorations_stay_and_the_header_bar_under_them_has_no_menu_button()
    {
        var window = Show(HostOs.MacOS);

        Assert.False(window.ExtendClientAreaToDecorationsHint);
        var header = Part<HeaderBar>(window, "HeaderBar");
        Assert.NotNull(header);
        Assert.True(header.IsEffectivelyVisible);
        Assert.Equal(0, header.TranslatePoint(default, window)!.Value.Y);
        Assert.Null(Part<Button>(window, "MenuButton"));
        Assert.Null(Part<Button>(window, "TitleButton"));
        Assert.Equal("Kitara", window.Title);
        window.Close();
    }

    [AvaloniaFact]
    public void On_Linux_the_window_managers_decorations_stay_and_the_header_bar_with_the_menu_button_sits_under_them()
    {
        var window = Show(HostOs.Linux);

        Assert.False(window.ExtendClientAreaToDecorationsHint);
        var caption = Part<HeaderBar>(window, "HeaderBar");
        Assert.NotNull(caption);
        Assert.Equal(0, caption.TranslatePoint(default, window)!.Value.Y);
        Assert.True(Part<Button>(window, "MenuButton")!.IsEffectivelyVisible);
        Assert.Equal("Kitara", window.Title);
        window.Close();
    }

    [AvaloniaFact]
    public void Double_clicking_the_empty_header_bar_maximises_and_again_restores()
    {
        var window = Show(HostOs.Windows);
        var caption = Part<HeaderBar>(window, "HeaderBar")!;
        var point = caption.TranslatePoint(new Point(caption.Bounds.Width / 2, caption.Bounds.Height / 2), window)!.Value;

        DoubleClick(window, point);
        Assert.Equal(WindowState.Maximized, window.WindowState);

        // Let the double-click time pass, or the next two clicks would count as the third and fourth.
        Thread.Sleep(Application.Current!.PlatformSettings!.GetDoubleTapTime(PointerType.Mouse) + TimeSpan.FromMilliseconds(50));
        DoubleClick(window, point);
        Assert.Equal(WindowState.Normal, window.WindowState);
        window.Close();
    }

    private static void DoubleClick(Window window, Point point)
    {
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public void Avalonias_experimental_X11_drawn_decorations_are_off()
    {
        var options = KitaraPlatformOptions.X11;

#pragma warning disable AVALONIA_X11_CSD, AVALONIA_X11_FORCE_CSD
        Assert.False(options.EnableDrawnDecorations);
        Assert.False(options.ForceDrawnDecorations);
#pragma warning restore AVALONIA_X11_CSD, AVALONIA_X11_FORCE_CSD
    }
}
