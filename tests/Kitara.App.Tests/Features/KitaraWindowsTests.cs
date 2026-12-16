using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.App.Commands;
using Kitara.App.Features.Messages;
using Kitara.App.Features.Preferences;
using Kitara.App.Features.Toolbar;
using Kitara.App.Localisation;
using Kitara.Platform;
using Kitara.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests.Features;

/// <summary>
/// Every Kitara window, not only the main one: the dialogs over the main window (Preferences, the
/// header bar's button editor, and a message over either) run the <b>Hotkeys</b> while they are
/// active, and on macOS show the same global menu. Headless, over a real settings store; the main
/// window has no view model, so its <b>Commands</b> run without effect and the tests watch which
/// ones run.
/// </summary>
public sealed class KitaraWindowsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "kitara-windows-" + Guid.NewGuid().ToString("N"));
    private readonly SettingsStore _settings;
    private readonly List<string> _ran = [];
    private MainWindow? _window;

    public KitaraWindowsTests()
    {
        _settings = SettingsStore.Open(_folder, NullLogger<SettingsStore>.Instance);
    }

    public void Dispose()
    {
        _window?.Close();
        _settings.Dispose();
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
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

    private static RawInputModifiers Command => Host.Os == HostOs.MacOS ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private MainWindow ShowMainWindow(HostOs? os = null)
    {
        MainWindow window = null!;
        var languages = Languages.For(System.Globalization.CultureInfo.GetCultureInfo("en-GB"), pseudoLocaleListed: false);
        window = new MainWindow
        {
            HostOs = os ?? Host.Os,
            Width = 1280,
            Height = 800,
            Settings = _settings,
            Preferences = new PreferencesDialog(new PreferencesContext(_settings, new NoExit()), () => [new LanguageSection(languages), new HotkeysSection(window.Commands, window.HostOs)]),
        };
        window.Commands.Ran += (_, name) => _ran.Add(name);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        _window = window;
        return window;
    }

    private static void Press(Window window, Key key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, PhysicalKey.None, null);
        window.KeyRelease(key, modifiers, PhysicalKey.None, null);
        Dispatcher.UIThread.RunJobs();
    }

    private static T Part<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static void Focus(Control control)
    {
        control.Focus();
        Dispatcher.UIThread.RunJobs();
    }

    private static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static PreferencesWindow OpenPreferences(MainWindow window)
    {
        _ = window.Commands.RunAsync(CommandNames.EditPreferences);
        Dispatcher.UIThread.RunJobs();
        return window.OwnedWindows.OfType<PreferencesWindow>().Single();
    }

    private static PreferencesWindow OpenHotkeysTab(MainWindow window)
    {
        var preferences = OpenPreferences(window);
        var tabs = Part<TabControl>(preferences, "Tabs");
        tabs.SelectedItem = tabs.Items.OfType<TabItem>().Single(t => (string?)t.Header == "Hotkeys");
        Dispatcher.UIThread.RunJobs();
        return preferences;
    }

    /// <summary>Opens a message over the Preferences dialog: Assign with no action selected says so.</summary>
    private static MessageDialog OpenMessageOver(PreferencesWindow preferences)
    {
        Click(Part<Button>(preferences, "AssignButton"));
        return preferences.OwnedWindows.OfType<MessageDialog>().Single();
    }

    private static ToolbarEditorWindow OpenToolbarEditor(MainWindow window)
    {
        _ = window.ConfigureToolbarAsync();
        Dispatcher.UIThread.RunJobs();
        return window.OwnedWindows.OfType<ToolbarEditorWindow>().Single();
    }

    [AvaloniaFact]
    public void Hotkeys_fire_while_a_dialog_or_a_message_over_it_is_active()
    {
        var window = ShowMainWindow();
        var preferences = OpenHotkeysTab(window);
        _ran.Clear();

        Focus(Part<ListBox>(preferences, "HotkeyList"));
        Press(preferences, Key.P, Command);
        var message = OpenMessageOver(preferences);
        Press(message, Key.S, Command);
        Click(Part<Button>(message, "OkButton"));
        preferences.Close();
        Dispatcher.UIThread.RunJobs();
        var editor = OpenToolbarEditor(window);
        Press(editor, Key.P, Command);

        Assert.Equal(["PlaybackPlayPause", "PlaybackStop", "PlaybackPlayPause"], _ran);
        editor.Close();
    }

    [AvaloniaFact]
    public void A_dialogs_own_controls_keep_the_keys_they_use()
    {
        var window = ShowMainWindow();
        var preferences = OpenHotkeysTab(window);
        _ran.Clear();

        // The capture box takes any key, bound or not.
        var capture = Part<TextBox>(preferences, "HotkeyCapture");
        Focus(capture);
        Press(preferences, Key.P, Command);
        Assert.Equal(Host.Os == HostOs.MacOS ? "⌘P" : "Ctrl+P", capture.Text);

        // A text box keeps select-all.
        var search = Part<TextBox>(preferences, "HotkeySearch");
        Focus(search);
        Press(preferences, Key.A, Command);

        Assert.Empty(_ran);
    }

    [AvaloniaFact]
    public void Enter_in_a_dialog_presses_its_default_button_even_when_it_is_a_hotkey()
    {
        _settings.Set(HotkeySettings.Keys, [new StoredHotkey("PlaybackStop", new Hotkey(Key.Enter, KeyModifiers.None).ToString(), false)]);
        var window = ShowMainWindow();
        Press(window, Key.Enter);
        Assert.Equal(["PlaybackStop"], _ran); // the main window runs it
        var preferences = OpenPreferences(window);
        _ran.Clear();

        preferences.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.None, null); // no release: it closes
        Dispatcher.UIThread.RunJobs();

        Assert.False(preferences.IsVisible); // Save closed the dialog
        Assert.Empty(_ran);
    }

    [AvaloniaFact]
    public void On_macOS_every_Kitara_window_shows_the_one_global_menu()
    {
        var window = ShowMainWindow(HostOs.MacOS);
        var menu = NativeMenu.GetMenu(window);
        Assert.NotNull(menu);

        var preferences = OpenHotkeysTab(window);
        var message = OpenMessageOver(preferences);
        Assert.Same(menu, NativeMenu.GetMenu(preferences));
        Assert.Same(menu, NativeMenu.GetMenu(message));
        Click(Part<Button>(message, "OkButton"));
        preferences.Close();
        Dispatcher.UIThread.RunJobs();
        var editor = OpenToolbarEditor(window);
        Assert.Same(menu, NativeMenu.GetMenu(editor));

        // A change refills that one menu in place, so every window shows it.
        _settings.Set(HotkeySettings.Keys, [new StoredHotkey("PlaybackStop", Hotkey.Parse("Cmd+Shift+S").ToString(), false)]);
        Dispatcher.UIThread.RunJobs();
        Assert.Same(menu, NativeMenu.GetMenu(window));
        Assert.Same(menu, NativeMenu.GetMenu(editor));
        editor.Close();
    }

    [AvaloniaTheory]
    [InlineData(HostOs.Windows)]
    [InlineData(HostOs.Linux)]
    public void Elsewhere_no_Kitara_window_has_a_global_menu(HostOs os)
    {
        var window = ShowMainWindow(os);

        var preferences = OpenPreferences(window);

        Assert.Null(NativeMenu.GetMenu(window));
        Assert.Null(NativeMenu.GetMenu(preferences));
        preferences.Close();
    }
}
