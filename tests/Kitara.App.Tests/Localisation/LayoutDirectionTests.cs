using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Kitara.App.Tests.Localisation;

/// <summary>
/// No layout mirroring for any language: in a right-to-left language the window keeps its
/// left-to-right layout (the menu button at the left, the player bar's buttons at the left).
/// Right-to-left text itself is still drawn right to left.
/// </summary>
public sealed class LayoutDirectionTests : PlaybackTestBase
{
    [AvaloniaTheory]
    [InlineData("he-IL")]
    [InlineData("ar-SA")]
    [InlineData("en-XA")]
    public void The_main_window_is_laid_out_left_to_right(string language)
    {
        using var culture = UiCulture.Use(language);
        using var viewModel = new MainWindowViewModel(_nowPlaying, _library);
        var window = new MainWindow { DataContext = viewModel };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(FlowDirection.LeftToRight, window.FlowDirection);
        Assert.All(window.GetVisualDescendants().OfType<Control>(), control => Assert.Equal(FlowDirection.LeftToRight, control.FlowDirection));
        window.Close();
    }
}
