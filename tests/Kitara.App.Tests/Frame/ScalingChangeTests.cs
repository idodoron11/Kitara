using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.App.Controls.TrackList;
using Kitara.App.Features.Preferences;
using Kitara.App.Localisation;
using Kitara.Platform;
using Kitara.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests.Frame;

/// <summary>
/// A window moved to a monitor with another scaling (headless: its render scaling changes while it
/// is shown) is laid out again on the new monitor's device pixels and drawn at its resolution, so
/// nothing is stretched or blurred.
/// </summary>
public sealed class ScalingChangeTests : PlaybackTestBase
{
    public static TheoryData<double> Scalings => [1.5, 2.0, 2.5];

    [AvaloniaTheory]
    [MemberData(nameof(Scalings))]
    public void The_main_window_moved_to_another_scaling_lays_out_on_its_device_pixels(double scaling)
    {
        using var viewModel = new MainWindowViewModel(_nowPlaying, _library);
        var window = new MainWindow { HostOs = HostOs.Windows, DataContext = viewModel, Width = 1280, Height = 800 };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        window.SetRenderScaling(scaling);

        AssertDrawnOnDevicePixels(window, scaling);
        // The track list draws its columns itself: their edges are fitted to the new device pixels too.
        var list = window.GetVisualDescendants().OfType<TrackListView>().Single();
        var edge = 0.0;
        foreach (var width in list.ColumnWidths)
        {
            edge += width;
            Assert.True(OnGrid(edge, scaling), $"a column edge at {edge} is off the {scaling} device-pixel grid");
        }

        window.Close();
    }

    [AvaloniaTheory]
    [MemberData(nameof(Scalings))]
    public void The_preferences_dialog_moved_to_another_scaling_lays_out_on_its_device_pixels(double scaling)
    {
        using var settings = SettingsStore.Open(Path.Combine(_folder, "settings"), NullLogger<SettingsStore>.Instance);
        using var viewModel = new MainWindowViewModel(_nowPlaying, _library);
        var languages = Languages.For(System.Globalization.CultureInfo.GetCultureInfo("en-GB"), pseudoLocaleListed: false);
        MainWindow window = null!;
        window = new MainWindow
        {
            DataContext = viewModel,
            Width = 1280,
            Height = 800,
            Settings = settings,
            Preferences = new PreferencesDialog(new PreferencesContext(settings, new NoExit()), () =>
                [new LanguageSection(languages), new ThemeModeSection(), new FontSection(), new HotkeysSection(window.Commands, window.HostOs)]),
        };
        window.Show();
        _ = window.Commands.RunAsync("EditPreferences");
        Dispatcher.UIThread.RunJobs();
        var preferences = window.OwnedWindows.OfType<PreferencesWindow>().Single();

        preferences.SetRenderScaling(scaling);

        AssertDrawnOnDevicePixels(preferences, scaling);
        preferences.Close();
        window.Close();
    }

    /// <summary>
    /// The frame has the window's size in device pixels, and every shown control starts and ends on
    /// a whole device pixel: edges between them are sharp, not shared by two half-covered pixels.
    /// Vector glyphs scaled to fit a box (a <see cref="Viewbox"/>, as in the scroll bars' arrows)
    /// have fractional bounds at any scaling and are left out.
    /// </summary>
    private static void AssertDrawnOnDevicePixels(Window window, double scaling)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using (var frame = window.CaptureRenderedFrame()!)
        {
            Assert.Equal(PixelSize.FromSize(window.ClientSize, scaling), frame.PixelSize);
        }

        var offGrid = new List<string>();
        foreach (var control in window.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible && c.Bounds.Width > 0 && c.Bounds.Height > 0))
        {
            if (control is Viewbox || control.FindAncestorOfType<Viewbox>() is not null) continue;
            if (control.TranslatePoint(default, window) is not { } topLeft) continue;
            var bottomRight = topLeft + new Point(control.Bounds.Width, control.Bounds.Height);
            if (OnGrid(topLeft.X, scaling) && OnGrid(topLeft.Y, scaling) && OnGrid(bottomRight.X, scaling) && OnGrid(bottomRight.Y, scaling)) continue;
            offGrid.Add($"{control.GetType().Name} {control.Name} at {topLeft} to {bottomRight}");
        }

        Assert.True(offGrid.Count == 0, $"{offGrid.Count} controls are off the {scaling} device-pixel grid:\n" + string.Join("\n", offGrid.Take(20)));
    }

    private static bool OnGrid(double dip, double scaling) => Math.Abs((dip * scaling) - Math.Round(dip * scaling)) < 0.01;

    private sealed class NoExit : IApplicationExit
    {
        public void Exit()
        {
        }

        public void Restart()
        {
        }
    }
}
