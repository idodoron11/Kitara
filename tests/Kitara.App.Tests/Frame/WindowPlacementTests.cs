using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Kitara.App.Features.Preferences;
using Kitara.App.Features.Toolbar;
using Kitara.App.Frame;
using Kitara.Platform;
using Kitara.Settings;
using static Kitara.App.Tests.Frame.FakeScreens;

namespace Kitara.App.Tests.Frame;

/// <summary>
/// Where Kitara's windows open: the main window's position, size and maximised state and the
/// dialogs' positions are <b>UI state</b> (a real settings store in a temporary folder), checked at
/// start-up against the screens (a fake screen list), so a window left on a monitor that is gone
/// comes back on the primary screen.
/// </summary>
public sealed class WindowPlacementTests : MainWindowTestBase
{
    private readonly FakeScreens _screens = new(
        Screen(0, 0, 1920, 1080, primary: true),
        Screen(1920, 0, 2560, 1440, scaling: 1.5));

    [AvaloniaFact]
    public void A_first_start_opens_the_main_window_at_the_default_size()
    {
        var window = ShowMainWindow();

        Assert.Equal(new Size(1400, 832), window.ClientSize);
        Assert.Equal(WindowState.Normal, window.WindowState);
        window.Close();
    }

    [AvaloniaFact]
    public void A_window_the_user_resized_opens_at_that_size_after_a_restart()
    {
        var window = ShowMainWindow();
        ResizeAsTheUser(window, new Size(1000, 700));
        window.Close();

        ReopenSettings();
        var reopened = ShowMainWindow();

        Assert.Equal(new Size(1000, 700), reopened.ClientSize);
        reopened.Close();
    }

    [AvaloniaFact]
    public void The_main_window_reopens_where_the_user_left_it_even_on_a_second_monitor()
    {
        var window = ShowMainWindow();
        window.Position = new PixelPoint(2300, 200);
        window.Close();

        ReopenSettings();
        var reopened = ShowMainWindow();

        Assert.Equal(new PixelPoint(2300, 200), reopened.Position);
        reopened.Close();
    }

    [AvaloniaFact]
    public void A_window_closed_maximised_reopens_maximised_and_restores_to_where_it_was_before()
    {
        var window = ShowMainWindow();
        window.Position = new PixelPoint(120, 80);
        ResizeAsTheUser(window, new Size(1000, 700));
        window.WindowState = WindowState.Maximized;
        // What the OS does to a maximised window: it fills the working area.
        window.Position = new PixelPoint(0, 0);
        window.Width = 1920;
        window.Height = 1040;
        Dispatcher.UIThread.RunJobs();
        window.Close();

        ReopenSettings();
        var reopened = ShowMainWindow();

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
        var window = ShowMainWindow();
        ResizeAsTheUser(window, new Size(1000, 700));
        window.Position = new PixelPoint(3200, 200);
        window.Close();

        // The second monitor is unplugged, and the primary one now runs at 150 %: the window is
        // 1500 × 1050 pixels there, centred in the 2880 × 1580 working area.
        _screens.Screens.Clear();
        _screens.Screens.Add(Screen(0, 0, 2880, 1620, scaling: 1.5, primary: true));
        ReopenSettings();
        var reopened = ShowMainWindow();

        Assert.Equal(new PixelPoint(690, 265), reopened.Position);
        Assert.Equal(new Size(1000, 700), reopened.ClientSize);
        reopened.Close();
    }

    [AvaloniaFact]
    public void A_window_partly_off_its_screen_stays_where_it_was()
    {
        var window = ShowMainWindow();
        ResizeAsTheUser(window, new Size(1000, 700));
        window.Position = new PixelPoint(-600, 500);
        window.Close();

        ReopenSettings();
        var reopened = ShowMainWindow();

        Assert.Equal(new PixelPoint(-600, 500), reopened.Position);
        reopened.Close();
    }

    [AvaloniaFact]
    public void A_window_with_too_little_left_on_any_screen_to_grab_comes_back_on_the_primary_screen()
    {
        var window = ShowMainWindow();
        ResizeAsTheUser(window, new Size(1000, 700));
        // Only a 20-pixel strip is left above the bottom of the working area.
        window.Position = new PixelPoint(400, 1020);
        window.Close();

        _screens.Screens.RemoveAt(1);
        ReopenSettings();
        var reopened = ShowMainWindow();

        Assert.Equal(new PixelPoint(460, 170), reopened.Position);
        reopened.Close();
    }

    [AvaloniaFact]
    public void A_window_larger_than_the_primary_screen_is_fitted_into_its_working_area()
    {
        var window = ShowMainWindow();
        window.Position = new PixelPoint(2000, 50);
        ResizeAsTheUser(window, new Size(2400, 1300));
        window.Close();

        _screens.Screens.RemoveAt(1);
        ReopenSettings();
        var reopened = ShowMainWindow();

        Assert.Equal(new PixelPoint(0, 0), reopened.Position);
        Assert.Equal(new Size(1920, 1040), reopened.ClientSize);
        reopened.Close();
    }

    [AvaloniaFact]
    public void The_preferences_dialog_left_on_a_monitor_that_is_gone_comes_back_on_the_primary_screen()
    {
        var owner = ShowMainWindow();
        var dialog = new PreferencesDialog(new PreferencesContext(_settings, _exit, _screens), () => []);
        var preferences = ShowPreferences(dialog, owner);
        preferences.Position = new PixelPoint(3000, 400);
        preferences.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new WindowPosition(3000, 400), _settings.Get(UiStateSettings.PreferencesWindowPosition));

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
        var owner = ShowMainWindow();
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

    private MainWindow ShowMainWindow()
    {
        var window = CreateWindow(HostOs.Windows, screens: _screens);
        WindowPlacement.Attach(window, _settings, RememberedPlacement.MainWindow, _screens);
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
}
