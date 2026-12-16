using System.Globalization;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Kitara.App.Features.Messages;
using Kitara.App.Localisation;
using Kitara.App.Theme;
using Kitara.Platform;
using Kitara.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests.Features;

/// <summary>
/// View ▸ Import/Export's settings snapshot items in the main window, headless, over a real settings
/// store in a temporary folder. The file pickers and restarting are fakes.
/// </summary>
public sealed class SettingsSnapshotMenuTests : IDisposable
{
    private static readonly string[] ImportExport = ["View", "Import/Export"];

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "kitara-snapshot-menu-" + Guid.NewGuid().ToString("N"));
    private readonly SettingsStore _settings;
    private readonly FakeApplicationExit _exit = new();
    private readonly List<string> _pickerTitles = [];
    private string? _pickedFile;
    private MainWindow? _window;

    public SettingsSnapshotMenuTests()
    {
        Directory.CreateDirectory(_folder);
        _settings = SettingsStore.Open(Path.Combine(_folder, "settings"), NullLogger<SettingsStore>.Instance);
    }

    public void Dispose()
    {
        _window?.Close();
        _settings.Dispose();
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private string SnapshotFile => Path.Combine(_folder, "snapshot.json");

    private sealed class FakeApplicationExit : IApplicationExit
    {
        public List<string> Calls { get; } = [];

        public void Exit() => Calls.Add("exit");

        public void Restart() => Calls.Add("restart");
    }

    private MainWindow ShowWindow()
    {
        _window = new MainWindow
        {
            HostOs = HostOs.Windows,
            Width = 1280,
            Height = 800,
            Settings = _settings,
            ApplicationExit = _exit,
            ShowOpenFileDialog = options =>
            {
                _pickerTitles.Add(options.Title!);
                return Task.FromResult(_pickedFile);
            },
            ShowSaveFileDialog = options =>
            {
                _pickerTitles.Add(options.Title!);
                return Task.FromResult(_pickedFile);
            },
        };
        _window.Show();
        Dispatcher.UIThread.RunJobs();
        return _window;
    }

    private void ClickItem(string label) => MainMenuDriver.Click(_window!, [.. ImportExport, label]);

    private void SaveSnapshot() => ClickItem("Save Settings Snapshot…");

    private void LoadSnapshot() => ClickItem("Load Settings Snapshot…");

    private bool CanUndo() =>
        MainMenuDriver.Find(_window!, ImportExport).Items.OfType<MenuItem>().Any(i => (string?)i.Header == "Undo Settings Load");

    private FlyoutBase MenuButtonFlyout() => _window!.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "MenuButton").Flyout!;

    private MessageDialog? Prompt() => _window!.OwnedWindows.OfType<MessageDialog>().SingleOrDefault();

    private void Answer(string button)
    {
        var prompt = Prompt() ?? throw new InvalidOperationException("No message is open.");
        prompt.GetVisualDescendants().OfType<Button>().Single(b => b.Name == button).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Import_export_holds_save_and_load_and_undo_shows_only_after_a_load()
    {
        ShowWindow();
        _pickedFile = SnapshotFile;

        Assert.Equal(
            ["Save Settings Snapshot…", "Load Settings Snapshot…"],
            MainMenuDriver.Find(_window!, ImportExport).Items.OfType<MenuItem>().Select(i => i.Header as string));
        MenuButtonFlyout().Hide(); // as Escape does; the next item is clicked from a fresh menu

        SaveSnapshot();
        LoadSnapshot();

        Assert.Equal(
            ["Save Settings Snapshot…", "Load Settings Snapshot…", "Undo Settings Load"],
            MainMenuDriver.Find(_window!, ImportExport).Items.OfType<MenuItem>().Select(i => i.Header as string));
    }

    [AvaloniaFact]
    public void A_snapshot_saved_from_the_menu_loads_back_and_the_load_can_be_undone()
    {
        ShowWindow();
        _settings.Set(FontSettings.Size, 12.0);
        _pickedFile = SnapshotFile;
        SaveSnapshot();
        _settings.Set(FontSettings.Size, 14.0);

        LoadSnapshot();

        Assert.Equal(12.0, _settings.Get(FontSettings.Size));
        Assert.Equal(["Save Settings Snapshot", "Load Settings Snapshot"], _pickerTitles);
        Assert.Null(Prompt()); // a font size needs no restart
        Assert.True(CanUndo());

        ClickItem("Undo Settings Load");

        Assert.Equal(14.0, _settings.Get(FontSettings.Size));
        Assert.False(CanUndo());
    }

    [AvaloniaFact]
    public void Cancelling_the_picker_changes_nothing()
    {
        ShowWindow();
        _settings.Set(FontSettings.Size, 12.0);
        _pickedFile = null;

        SaveSnapshot();
        LoadSnapshot();

        Assert.Equal(12.0, _settings.Get(FontSettings.Size));
        Assert.False(CanUndo());
        Assert.Null(Prompt());
    }

    [AvaloniaFact]
    public void A_load_that_needs_a_restart_offers_one_and_yes_restarts()
    {
        var languages = Languages.For(CultureInfo.GetCultureInfo("en-GB"), pseudoLocaleListed: true);
        languages.UiCultureFor(_settings); // as at start-up
        ShowWindow();
        _settings.Set(languages.Setting, PseudoLocale.Culture.Name);
        _pickedFile = SnapshotFile;
        SaveSnapshot();
        _settings.Set(languages.Setting, "en");

        LoadSnapshot();

        Assert.Equal(PseudoLocale.Culture.Name, _settings.Get(languages.Setting));
        Assert.Equal(Strings.SettingsSnapshotRestartQuestion, Prompt()?.Text);
        Answer("YesButton");
        Assert.Equal(["restart"], _exit.Calls);
    }

    [AvaloniaFact]
    public void Declining_the_restart_keeps_the_loaded_settings_for_the_next_start()
    {
        var languages = Languages.For(CultureInfo.GetCultureInfo("en-GB"), pseudoLocaleListed: true);
        languages.UiCultureFor(_settings);
        ShowWindow();
        _settings.Set(languages.Setting, PseudoLocale.Culture.Name);
        _pickedFile = SnapshotFile;
        SaveSnapshot();
        _settings.Set(languages.Setting, "en");

        LoadSnapshot();
        Answer("NoButton");

        Assert.Empty(_exit.Calls);
        Assert.Equal(PseudoLocale.Culture.Name, _settings.Get(languages.Setting));
    }

    [AvaloniaFact]
    public void A_file_that_is_not_a_snapshot_is_refused_with_a_notice()
    {
        ShowWindow();
        _settings.Set(FontSettings.Size, 12.0);
        File.WriteAllText(SnapshotFile, "not settings");
        _pickedFile = SnapshotFile;

        LoadSnapshot();

        Assert.Equal(Message.Format(Strings.SettingsSnapshotUnreadable, ("file", "snapshot.json")), Prompt()?.Text);
        Answer("OkButton");
        Assert.Equal(12.0, _settings.Get(FontSettings.Size));
        Assert.False(CanUndo());
    }

    [AvaloniaFact]
    public void A_snapshot_that_cannot_be_written_is_reported()
    {
        ShowWindow();
        _pickedFile = Path.Combine(_folder, "no such folder", "snapshot.json");

        SaveSnapshot();

        var text = Prompt()?.Text;
        Assert.NotNull(text);
        Assert.StartsWith(Message.Format(Strings.SettingsSnapshotNotSaved, ("file", "snapshot.json"), ("reason", "")), text, StringComparison.Ordinal);
        Answer("OkButton");
    }

    [AvaloniaFact]
    public void On_macOS_the_global_menu_holds_the_items_and_undo_shows_after_a_load_in_place()
    {
        _pickedFile = SnapshotFile;
        _window = new MainWindow
        {
            HostOs = HostOs.MacOS,
            Settings = _settings,
            ShowOpenFileDialog = _ => Task.FromResult<string?>(_pickedFile),
            ShowSaveFileDialog = _ => Task.FromResult<string?>(_pickedFile),
        };
        _window.Show();
        Dispatcher.UIThread.RunJobs();
        var menu = NativeMenu.GetMenu(_window)!;
        IEnumerable<string?> Items() =>
            menu.Items.OfType<NativeMenuItem>().Single(i => i.Header == "View").Menu!.Items.OfType<NativeMenuItem>()
                .Single(i => i.Header == "Import/Export").Menu!.Items.OfType<NativeMenuItem>().Select(i => i.Header);
        Assert.Equal(["Save Settings Snapshot…", "Load Settings Snapshot…"], Items());

        _ = _window.SaveSettingsSnapshotAsync(); // as the item's click does
        Dispatcher.UIThread.RunJobs();
        _ = _window.LoadSettingsSnapshotAsync(); // changes nothing, so no change event refills the menu
        Dispatcher.UIThread.RunJobs();

        Assert.Same(menu, NativeMenu.GetMenu(_window));
        Assert.Equal(["Save Settings Snapshot…", "Load Settings Snapshot…", "Undo Settings Load"], Items());
    }

    [AvaloniaFact]
    public void A_window_without_settings_has_no_snapshot_items()
    {
        _window = new MainWindow { HostOs = HostOs.Windows, Width = 1280, Height = 800 };
        _window.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.Throws<InvalidOperationException>(() => MainMenuDriver.Find(_window, "View"));
    }
}
