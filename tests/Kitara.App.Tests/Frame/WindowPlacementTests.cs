using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Kitara.App.Features.Preferences;
using Kitara.App.Features.Toolbar;
using Kitara.App.Frame;
using Kitara.Platform;
using Kitara.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using static Kitara.App.Tests.Frame.FakeScreens;

namespace Kitara.App.Tests.Frame;

/// <summary>
/// Where Kitara's windows open: the main window's position, size and maximised state and the
/// dialogs' positions are <b>UI state</b> (a real settings store in a temporary folder), checked at
/// start-up against the screens (a fake screen list), so a window left on a monitor that is gone
/// comes back on the primary screen.
/// </summary>
public sealed class WindowPlacementTests : PlaybackTestBase
{
    private readonly FakeScreens _screens = new(
        Screen(0, 0, 1920, 1080, primary: true),
        Screen(1920, 0, 2560, 1440, scaling: 1.5));

    private string SettingsFolder => Path.Combine(_folder, "settings");

    [AvaloniaFact]
    public void A_first_start_opens_the_main_window_at_the_default_size()
    {
        using var settings = OpenSettings();

        var window = ShowMainWindow(settings);

        Assert.Equal(new Size(1400, 832), window.ClientSize);
        Assert.Equal(WindowState.Normal, window.WindowState);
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

    [AvaloniaFact]
    public void The_main_window_reopens_where_the_user_left_it_even_on_a_second_monitor()
    {
        using (var settings = OpenSettings())
        {
            var window = ShowMainWindow(settings);
            window.Position = new PixelPoint(2300, 200);
            window.Close();
        }

        using var restarted = OpenSettings();
        var reopened = ShowMainWindow(restarted);

        Assert.Equal(new PixelPoint(2300, 200), reopened.Position);
        reopened.Close();
    }

    [AvaloniaFact]
    public void A_window_closed_maximised_reopens_maximised_and_restores_to_where_it_was_before()
    {
        using (var settings = OpenSettings())
        {
            var window = ShowMainWindow(settings);
            window.Position = new PixelPoint(120, 80);
            ResizeAsTheUser(window, new Size(1000, 700));
            window.WindowState = WindowState.Maximized;
            // What the OS does to a maximised window: it fills the working area.
            window.Position = new PixelPoint(0, 0);
            window.Width = 1920;
            window.Height = 1040;
            Dispatcher.UIThread.RunJobs();
            window.Close();
        }

        using var restarted = OpenSettings();
        var reopened = ShowMainWindow(restarted);

        Assert.Equal(WindowState.Maximized, reopened.WindowState);
        reopened.WindowState = WindowState.Normal;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new PixelPoint(120, 80), reopened.Position);
        Assert.Equal(new Size(1000, 700), reopened.ClientSize);
        reopened.Close();
    }

    [AvaloniaFact]
    public void A_window_left_on_a_monitor_that_is_gone_comes_back_centred_on_the_primary_screen()
    {
        using (var settings = OpenSettings())
        {
            var window = ShowMainWindow(settings);
            ResizeAsTheUser(window, new Size(1000, 700));
            window.Position = new PixelPoint(3200, 200);
            window.Close();
        }

        // The second monitor is unplugged, and the primary one now runs at 150 %: the window is
        // 1500 × 1050 pixels there, centred in the 2880 × 1580 working area.
        _screens.Screens.Clear();
        _screens.Screens.Add(Screen(0, 0, 2880, 1620, scaling: 1.5, primary: true));
        using var restarted = OpenSettings();
        var reopened = ShowMainWindow(restarted);

        Assert.Equal(new PixelPoint(690, 265), reopened.Position);
        Assert.Equal(new Size(1000, 700), reopened.ClientSize);
        reopened.Close();
    }

    [AvaloniaFact]
    public void A_window_partly_off_its_screen_stays_where_it_was()
    {
        using (var settings = OpenSettings())
        {
            var window = ShowMainWindow(settings);
            ResizeAsTheUser(window, new Size(1000, 700));
            window.Position = new PixelPoint(-600, 500);
            window.Close();
        }

        using var restarted = OpenSettings();
        var reopened = ShowMainWindow(restarted);

        Assert.Equal(new PixelPoint(-600, 500), reopened.Position);
        reopened.Close();
    }

    [AvaloniaFact]
    public void A_window_with_too_little_left_on_any_screen_to_grab_comes_back_on_the_primary_screen()
    {
        using (var settings = OpenSettings())
        {
            var window = ShowMainWindow(settings);
            ResizeAsTheUser(window, new Size(1000, 700));
            // Only a 20-pixel strip is left above the bottom of the working area.
            window.Position = new PixelPoint(400, 1020);
            window.Close();
        }

        _screens.Screens.RemoveAt(1);
        using var restarted = OpenSettings();
        var reopened = ShowMainWindow(restarted);

        Assert.Equal(new PixelPoint(460, 170), reopened.Position);
        reopened.Close();
    }

    [AvaloniaFact]
    public void A_window_larger_than_the_primary_screen_is_fitted_into_its_working_area()
    {
        using (var settings = OpenSettings())
        {
            var window = ShowMainWindow(settings);
            window.Position = new PixelPoint(2000, 50);
            ResizeAsTheUser(window, new Size(2400, 1300));
            window.Close();
        }

        _screens.Screens.RemoveAt(1);
        using var restarted = OpenSettings();
        var reopened = ShowMainWindow(restarted);

        Assert.Equal(new PixelPoint(0, 0), reopened.Position);
        Assert.Equal(new Size(1920, 1040), reopened.ClientSize);
        reopened.Close();
    }

    [AvaloniaFact]
    public void The_preferences_dialog_left_on_a_monitor_that_is_gone_comes_back_on_the_primary_screen()
    {
        using var settings = OpenSettings();
        var owner = ShowMainWindow(settings);
        var dialog = new PreferencesDialog(new PreferencesContext(settings, new NoExit(), _screens), () => []);
        var preferences = ShowPreferences(dialog, owner);
        preferences.Position = new PixelPoint(3000, 400);
        preferences.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new WindowPosition(3000, 400), settings.Get(UiStateSettings.PreferencesWindowPosition));

        _screens.Screens.RemoveAt(1);
        var again = ShowPreferences(dialog, owner);

        // The dialog is 760 × 540, centred in the 1920 × 1040 working area.
        Assert.Equal(new PixelPoint(580, 250), again.Position);
        again.Close();
        owner.Close();
    }

    [AvaloniaFact]
    public void The_toolbar_editor_reopens_where_it_was_left_and_comes_back_when_its_monitor_is_gone()
    {
        using var settings = OpenSettings();
        var owner = ShowMainWindow(settings);
        var editor = ShowToolbarEditor(owner);
        editor.Position = new PixelPoint(2500, 300);
        editor.Close();
        Dispatcher.UIThread.RunJobs();

        var again = ShowToolbarEditor(owner);
        Assert.Equal(new PixelPoint(2500, 300), again.Position);
        again.Close();
        Dispatcher.UIThread.RunJobs();

        _screens.Screens.RemoveAt(1);
        var back = ShowToolbarEditor(owner);
        // The editor is 790 × 480, centred in the 1920 × 1040 working area.
        Assert.Equal(new PixelPoint(565, 280), back.Position);
        back.Close();
        owner.Close();
    }

    private SettingsStore OpenSettings() => SettingsStore.Open(SettingsFolder, NullLogger<SettingsStore>.Instance);

    private MainWindow ShowMainWindow(ISettingsStore settings)
    {
        var window = new MainWindow
        {
            HostOs = HostOs.Windows,
            DataContext = new MainWindowViewModel(_nowPlaying, _library),
            Settings = settings,
            ScreenList = _screens,
        };
        WindowPlacement.Attach(window, settings, RememberedPlacement.MainWindow, _screens);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static PreferencesWindow ShowPreferences(PreferencesDialog dialog, Window owner)
    {
        _ = dialog.ShowAsync(owner);
        Dispatcher.UIThread.RunJobs();
        return owner.OwnedWindows.OfType<PreferencesWindow>().Single();
    }

    private static ToolbarEditorWindow ShowToolbarEditor(MainWindow owner)
    {
        _ = owner.ConfigureToolbarAsync();
        Dispatcher.UIThread.RunJobs();
        return owner.OwnedWindows.OfType<ToolbarEditorWindow>().Single();
    }

    /// <summary>Resizes the shown window, as dragging its border does.</summary>
    private static void ResizeAsTheUser(Window window, Size size)
    {
        window.Width = size.Width;
        window.Height = size.Height;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(size, window.ClientSize);
    }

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
