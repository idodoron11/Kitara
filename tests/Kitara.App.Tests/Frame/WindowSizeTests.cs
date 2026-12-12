using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Kitara.App.Frame;
using Kitara.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests.Frame;

/// <summary>The main window's size, kept as <b>UI state</b> across restarts (a real settings store in a temporary folder).</summary>
public sealed class WindowSizeTests : PlaybackTestBase
{
    private string SettingsFolder => Path.Combine(_folder, "settings");

    [AvaloniaFact]
    public void A_first_start_opens_the_main_window_at_the_factory_size()
    {
        using var settings = OpenSettings();

        var window = ShowMainWindow(settings);

        Assert.Equal(new Size(1400, 832), window.ClientSize);
        window.Close();
    }

    [AvaloniaFact]
    public void A_window_the_user_resized_opens_at_that_size_after_a_restart()
    {
        using (var settings = OpenSettings())
        {
            var window = ShowMainWindow(settings);
            ResizeAsTheUser(window, new Size(1000, 700));
            window.Close();
        }

        using var restarted = OpenSettings();
        var reopened = ShowMainWindow(restarted);

        Assert.Equal(new Size(1000, 700), reopened.ClientSize);
        reopened.Close();
    }

    private SettingsStore OpenSettings() => SettingsStore.Open(SettingsFolder, NullLogger<SettingsStore>.Instance);

    private MainWindow ShowMainWindow(ISettingsStore settings)
    {
        var window = new MainWindow { DataContext = new MainWindowViewModel(_player, _library) };
        RememberedWindowSize.Attach(window, settings, UiStateSettings.MainWindowSize);
        window.Show();
        return window;
    }

    /// <summary>Resizes the shown window, as dragging its border does.</summary>
    private static void ResizeAsTheUser(Window window, Size size)
    {
        window.Width = size.Width;
        window.Height = size.Height;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(size, window.ClientSize);
    }
}
