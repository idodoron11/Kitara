using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Kitara.App.Commands;
using IconControl = Kitara.App.Controls.Icon;
using Kitara.App.Controls.TrackList;
using Kitara.App.Features.Preferences;
using Kitara.App.Features.Toolbar;
using Kitara.App.Frame;
using Kitara.App.Localisation;
using Kitara.Audio;
using Kitara.Library;
using Kitara.Platform;
using Kitara.Settings;

namespace Kitara.App;

public sealed partial class MainWindow : Window
{
    private HostOs _hostOs;
    private NativeMenu? _macMenu;
    private HeaderBar? _headerBar;
    private readonly Button _menuButton;
    private readonly MenuFlyout _menu;
    private readonly Dictionary<string, Func<Task>> _menuActions = new(StringComparer.Ordinal);
    private WindowState _stateBeforeMinimise = WindowState.Normal;
    private IReadOnlyList<HeaderButton> _headerButtons = HeaderBarSettings.Buttons.Default;
    private bool _headerBarShown = HeaderBarSettings.Visible.Default;

    public MainWindow()
    {
        InitializeComponent();
        _menu = new MainMenuFlyout(FillMenu);
        _menuButton = new Button
        {
            Name = "MenuButton",
            Classes = { "menuButton" },
            Content = new IconControl { [!IconControl.DataProperty] = this.GetResourceObservable("Icon.Menu").ToBinding() },
            Flyout = _menu,
        };
        ToolTip.SetTip(_menuButton, Strings.MenuButtonTip);
        RegisterCommands();
        ContextMenu = WindowContextMenu();
        ApplyMetrics();
        HostOs = Host.Os;
        LocalHotkeys.Attach(this, Commands, Hotkeys, () => HostOs);
        ShowOpenFileDialog = ShowStorageProviderDialogAsync;
        ShowFolderDialog = ShowStorageProviderFolderDialogAsync;
        ShowAddFilesDialog = ShowStorageProviderFilesDialogAsync;
        ShowSaveFileDialog = ShowStorageProviderSaveDialogAsync;
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        ContentArea.AddHandler(DragDrop.DropEvent, OnTrackListDrop);
    }

    private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

    /// <summary>What the track list pokes while it scrolls (the composition root gives Platform's); does nothing by default.</summary>
    public IScrollWake ScrollWake
    {
        get => TrackList.Wake;
        init => TrackList.Wake = value;
    }

    /// <summary>
    /// The OS whose window frame, menu and <b>Hotkeys</b> are used (defaults to the running OS;
    /// tests pick one). Windows: the client area is extended, Avalonia draws only minimise, maximise
    /// and close, and the header bar with the menu button is the caption row; while the header bar
    /// is hidden, the OS draws its own title bar. macOS: the native caption bar with traffic lights
    /// (dark, because the window is Dark) and the header bar under it, with no menu button; the main
    /// menu is the global menu bar and the bundle supplies the name in it. Linux: the window
    /// manager's decorations, with the header bar and its menu button under them.
    /// </summary>
    public HostOs HostOs
    {
        get => _hostOs;
        init => ApplyChrome(value);
    }

    private void ApplyChrome(HostOs os)
    {
        _hostOs = os;
        if (_headerBar is not null)
        {
            Frame.Children.Remove(_headerBar);
            if (_headerBar.Child is DockPanel dock) dock.Children.Remove(_menuButton);
        }
        _headerBar = new HeaderBar(Commands, os == HostOs.MacOS ? null : _menuButton) { Buttons = _headerButtons };
        _headerBar.ConfigureRequested += (_, _) => _ = ConfigureToolbarAsync();
        DockPanel.SetDock(_headerBar, Dock.Top);
        Frame.Children.Insert(0, _headerBar);
        ShowHeaderBar(_headerBarShown);
        ShowMacMenu();
    }

    /// <summary>
    /// macOS: puts the main menu, as it is now, in the global menu bar; elsewhere none. The window
    /// keeps one menu and refills it: the native menu bar throws if it is given a different one.
    /// Every dialog over the window shows the same menu (<see cref="Adopt"/>).
    /// </summary>
    private void ShowMacMenu()
    {
        if (_hostOs != HostOs.MacOS)
        {
            NativeMenu.SetMenu(this, null);
            return;
        }
        _macMenu ??= new NativeMenu();
        MacMainMenu.Fill(_macMenu, BuildMenu(), RunAsync);
        if (!ReferenceEquals(NativeMenu.GetMenu(this), _macMenu)) NativeMenu.SetMenu(this, _macMenu);
    }

    // Which main window each dialog belongs to, so a dialog is adopted once.
    private static readonly ConditionalWeakTable<Window, MainWindow> Dialogs = [];

    static MainWindow()
    {
        // A window gets its owner just before it shows, so its menu is in place from the start.
        WindowBase.OwnerProperty.Changed.AddClassHandler<Window>(OnOwnerChanged);
    }

    /// <summary>
    /// A window shown over a main window, or over one of its dialogs (a message over Preferences),
    /// is a Kitara window too: the main window adopts it.
    /// </summary>
    private static void OnOwnerChanged(Window window, AvaloniaPropertyChangedEventArgs change)
    {
        if (window is MainWindow || Dialogs.TryGetValue(window, out _)) return;
        for (var owner = change.NewValue as WindowBase; owner is not null; owner = owner.Owner)
        {
            if (owner is not MainWindow main) continue;
            Dialogs.Add(window, main);
            main.Adopt(window);
            return;
        }
    }

    /// <summary>
    /// Makes a dialog behave as a Kitara window: while it is active, the <b>Hotkeys</b> run this
    /// window's <b>Commands</b>, and on macOS it shows this window's global menu, the same menu
    /// instance, which the refills keep up to date.
    /// </summary>
    private void Adopt(Window dialog)
    {
        LocalHotkeys.AttachToDialog(dialog, Commands, Hotkeys, () => HostOs);
        if (_hostOs == HostOs.MacOS && _macMenu is not null) NativeMenu.SetMenu(dialog, _macMenu);
    }

    /// <summary>
    /// Runs the <b>Commands</b> from this window's menu, its <b>Hotkeys</b> and tests; the window
    /// registers its handlers here. The composition root builds the macOS application menu from it.
    /// </summary>
    public CommandDispatcher Commands { get; } = new();

    /// <summary>
    /// The Preferences dialog that <c>EditPreferences</c> opens over this window. Until one is
    /// given (tests that need no settings), the <b>Command</b> has no handler and stays hidden.
    /// </summary>
    public PreferencesDialog? Preferences
    {
        get => _preferences;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            _preferences = value;
            Commands.Register(CommandNames.EditPreferences, () => value.ShowAsync(this));
            ShowMacMenu();
        }
    }

    private readonly PreferencesDialog? _preferences;

    /// <summary>How the exit and restart <b>Commands</b> end Kitara (the composition root gives the desktop's).</summary>
    public IApplicationExit ApplicationExit { get; init; } = new CloseWindowExit();

    /// <summary>Until the composition root gives one: exiting or restarting shuts the application down, with no new start.</summary>
    private sealed class CloseWindowExit : IApplicationExit
    {
        public void Exit() => (Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.TryShutdown();

        public void Restart() => Exit();
    }

    /// <summary>The window's <b>Command</b> handlers and menu-only actions; a <b>Command</b> without one stays hidden.</summary>
    private void RegisterCommands()
    {
        Commands.Register("FileOpenUrl", OpenFileAsync);
        Commands.Register(CommandNames.FileScanNewMedia, ScanFolderAsync);
        Commands.Register("GeneralExitApplication", () => ApplicationExit.Exit());
        Commands.Register("GeneralRestart", () => ApplicationExit.Restart());
        Commands.Register("EditSelectAll", TrackList.SelectAll);
        Commands.Register(CommandNames.PlaybackPlayPause, () => Run(ViewModel?.PlayerBar.PlayPauseCommand));
        Commands.Register("PlaybackStop", () => Run(ViewModel?.PlayerBar.StopCommand));
        foreach (var (name, seconds) in new[]
        {
            ("PlaybackSkipBack", -5), ("PlaybackSkipForward", 5),
            ("PlaybackMediumSkipBack", -20), ("PlaybackMediumSkipForward", 20),
            ("PlaybackLargeSkipBack", -60), ("PlaybackLargeSkipForward", 60),
        })
        {
            Commands.Register(name, () => ViewModel?.PlayerBar.Skip(TimeSpan.FromSeconds(seconds)));
        }
        Commands.Register("ViewApplicationMinimise", ToggleMinimised);
        Commands.Register("ViewToggleShowHeaderBar", () => SetHeaderBarShown(!_headerBarShown));
        // A separator between header-bar buttons: offered in the button editor, it runs nothing.
        Commands.Register(HeaderButton.Separator, () => { });
        _menuActions[MainMenu.AddFilesToLibrary] = AddFilesAsync;

        static void Run(System.Windows.Input.ICommand? command)
        {
            if (command is not null && command.CanExecute(null)) command.Execute(null);
        }
    }

    /// <summary>The window's context menu: "Show Header Bar", the way back to a hidden header bar besides its <b>Hotkey</b>.</summary>
    private ContextMenu WindowContextMenu()
    {
        var show = new MenuItem { Name = "ShowHeaderBarItem", Header = Strings.ShowHeaderBar, ToggleType = MenuItemToggleType.CheckBox };
        show.Click += (_, _) => _ = Commands.RunAsync("ViewToggleShowHeaderBar");
        var menu = new ContextMenu { Items = { show } };
        menu.Opening += (_, _) => show.IsChecked = _headerBarShown;
        return menu;
    }

    /// <summary>Whether the header bar shows now.</summary>
    public bool IsHeaderBarShown => _headerBarShown;

    /// <summary>Shows or hides the header bar and remembers it as <b>UI state</b>.</summary>
    private void SetHeaderBarShown(bool shown)
    {
        ShowHeaderBar(shown);
        _settings?.Set(HeaderBarSettings.Visible, shown);
    }

    private void ShowHeaderBar(bool shown)
    {
        _headerBarShown = shown;
        if (_headerBar is not null) _headerBar.IsVisible = shown;
        // Windows: the header bar is the caption row; without it the OS draws its own title bar, so
        // the window can still be moved.
        ExtendClientAreaToDecorationsHint = _hostOs == HostOs.Windows && shown;
    }

    /// <summary>
    /// Opens the header bar's button editor over this window; Save stores the buttons (a
    /// <b>Preference</b>), or keeps them in memory, until the window closes, when it has no settings.
    /// </summary>
    public async Task ConfigureToolbarAsync()
    {
        var editor = new ToolbarEditorWindow(Commands, _headerButtons);
        if (_settings is not null) WindowPlacement.Attach(editor, _settings, RememberedPlacement.ToolbarEditor, ScreenList);
        await editor.ShowDialog(this);
        if (editor.Result is not { } buttons) return;
        if (_settings is not null) _settings.Set(HeaderBarSettings.Buttons, buttons);
        else ShowHeaderButtons(buttons);
    }

    private void ShowHeaderButtons(IReadOnlyList<HeaderButton> buttons)
    {
        _headerButtons = buttons;
        if (_headerBar is not null) _headerBar.Buttons = buttons;
    }

    private void ToggleMinimised()
    {
        if (WindowState == WindowState.Minimized)
        {
            WindowState = _stateBeforeMinimise;
        }
        else
        {
            _stateBeforeMinimise = WindowState;
            WindowState = WindowState.Minimized;
        }
    }

    /// <summary>
    /// The settings that hold the user's <b>Hotkeys</b>, read at each key press. Until given (tests
    /// that need no settings), the window uses its OS's default <b>Hotkeys</b> and has no settings
    /// snapshot items. On macOS the global menu bar is rebuilt when they change, so its key
    /// equivalents follow.
    /// </summary>
    public ISettingsStore? Settings
    {
        get => _settings;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            _settings = value;
            value.Changed += OnSettingsChanged;
            RegisterSnapshotActions();
            ShowHeaderButtons(value.Get(HeaderBarSettings.Buttons));
            ShowHeaderBar(value.Get(HeaderBarSettings.Visible));
            ShowMacMenu();
        }
    }

    private readonly ISettingsStore? _settings;

    /// <summary>The screens a dialog's remembered position is checked against; by default the platform's.</summary>
    public IScreenList? ScreenList { get; init; }

    private void OnSettingsChanged(object? sender, SettingsChange change)
    {
        if (Dispatcher.UIThread.CheckAccess()) Follow(change);
        else Dispatcher.UIThread.Post(() => Follow(change));
    }

    private void Follow(SettingsChange change)
    {
        if (_settings is not { } settings) return;
        if (change.ChangedIds.Contains(HeaderBarSettings.Buttons.Id)) ShowHeaderButtons(settings.Get(HeaderBarSettings.Buttons));
        if (change.ChangedIds.Contains(HeaderBarSettings.Visible.Id)) ShowHeaderBar(settings.Get(HeaderBarSettings.Visible));
        if (_hostOs == HostOs.MacOS) ShowMacMenu();
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_settings is not null) _settings.Changed -= OnSettingsChanged;
        base.OnClosed(e);
    }

    /// <summary>The <b>Hotkeys</b> in effect now.</summary>
    private IReadOnlyList<HotkeyBinding> Hotkeys() =>
        Settings is { } settings ? HotkeySettings.InEffect(HostOs, settings) : DefaultHotkeys.For(HostOs);

    /// <summary>The main menu as it shows now, with the <b>Hotkeys</b> in effect.</summary>
    private IReadOnlyList<MenuEntry> BuildMenu() =>
        MainMenu.Build(Commands.IsVisible, IsActionShown, Hotkeys());

    /// <summary>
    /// The menu button's menu, filled afresh each time just before it opens, so it shows what works
    /// now. Items added in the flyout's Opening event are not shown, so the filling comes first.
    /// </summary>
    private sealed class MainMenuFlyout(Action fill) : MenuFlyout
    {
        protected override bool ShowAtCore(Control placementTarget, bool showAtPointer = false)
        {
            fill();
            return base.ShowAtCore(placementTarget, showAtPointer);
        }
    }

    private void FillMenu()
    {
        _menu.Items.Clear();
        foreach (var item in MenuItems.Build(BuildMenu(), RunAsync)) _menu.Items.Add(item);
    }

    private Task RunAsync(MenuEntry entry) => entry.Kind == MenuEntryKind.Action
        ? _menuActions[entry.Target!]()
        : Commands.RunAsync(entry.Target!);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == FontSizeProperty || change.Property == FontFamilyProperty) ApplyMetrics();
    }

    /// <summary>Sizes follow the UI font, so each OS's font and a larger font size fit.</summary>
    private void ApplyMetrics()
    {
        var metrics = FrameMetrics.Measure(FontFamily, FontSize);
        metrics.ApplyTo(Resources);
        ExtendClientAreaTitleBarHeightHint = metrics.CaptionHeight;
    }

    /// <summary>
    /// Shows the OS file dialog with the given options and returns the picked file's local path, or
    /// null. Defaults to Avalonia's storage provider; tests stand in for the OS dialog here.
    /// </summary>
    public Func<FilePickerOpenOptions, Task<string?>> ShowOpenFileDialog { get; init; }

    /// <summary>The open-file dialog's options: supported audio files by default, "All files" offered.</summary>
    public static FilePickerOpenOptions OpenFileDialogOptions() => new()
    {
        Title = Strings.OpenStreamDialogTitle,
        AllowMultiple = false,
        FileTypeFilter =
        [
            new FilePickerFileType(Strings.AudioFilesFilter)
            {
                Patterns = [.. SupportedFiles.Extensions.Select(extension => "*" + extension)],
            },
            new FilePickerFileType(Strings.AllFilesFilter) { Patterns = ["*.*"] },
        ],
    };

    /// <summary>
    /// Shows the OS folder picker with the given options and returns the picked folder's local path,
    /// or null. Defaults to Avalonia's storage provider; tests stand in for the OS picker here.
    /// </summary>
    public Func<FolderPickerOpenOptions, Task<string?>> ShowFolderDialog { get; init; }

    /// <summary>
    /// Shows the OS file picker with the given options and returns the picked files' local paths
    /// (none if cancelled). Defaults to Avalonia's storage provider; tests stand in for the OS picker here.
    /// </summary>
    public Func<FilePickerOpenOptions, Task<IReadOnlyList<string>>> ShowAddFilesDialog { get; init; }

    /// <summary>The scan picker's options: one folder.</summary>
    public static FolderPickerOpenOptions ScanFolderDialogOptions() => new()
    {
        Title = Strings.ScanFolderDialogTitle,
        AllowMultiple = false,
    };

    /// <summary>
    /// The add-files picker's options: several files, filtered to the extensions a <b>Scan</b> takes
    /// (no "All files": other files would not be added).
    /// </summary>
    public static FilePickerOpenOptions AddFilesDialogOptions() => new()
    {
        Title = Strings.AddFilesDialogTitle,
        AllowMultiple = true,
        FileTypeFilter =
        [
            new FilePickerFileType(Strings.AudioFilesFilter)
            {
                Patterns = [.. ScannedFiles.Extensions.Order(StringComparer.Ordinal).Select(extension => "*" + extension)],
            },
        ],
    };

    /// <summary>Asks the OS folder picker for a folder and adds it to the Library (a <b>Scan</b>).</summary>
    public async Task ScanFolderAsync()
    {
        var path = await ShowFolderDialog(ScanFolderDialogOptions());
        if (path is not null) await AddAsync([path]);
    }

    /// <summary>Asks the OS file picker for files and adds them to the Library under the Scan's rules.</summary>
    public async Task AddFilesAsync()
    {
        var paths = await ShowAddFilesDialog(AddFilesDialogOptions());
        if (paths.Count > 0) await AddAsync(paths);
    }

    /// <summary>Asks the OS file dialog for one file and hands its path to the view model.</summary>
    public async Task OpenFileAsync()
    {
        var path = await ShowOpenFileDialog(OpenFileDialogOptions());
        if (path is not null) await OpenAsync(path);
    }

    private async Task<string?> ShowStorageProviderDialogAsync(FilePickerOpenOptions options)
    {
        var files = await StorageProvider.OpenFilePickerAsync(options);
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    private async Task<string?> ShowStorageProviderFolderDialogAsync(FolderPickerOpenOptions options)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(options);
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    private async Task<IReadOnlyList<string>> ShowStorageProviderFilesDialogAsync(FilePickerOpenOptions options)
    {
        var files = await StorageProvider.OpenFilePickerAsync(options);
        return [.. files.Select(file => file.TryGetLocalPath()).OfType<string>()];
    }

    private static void OnDragOver(object? sender, DragEventArgs e) =>
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;

    /// <summary>
    /// A drop on the track list (the content area) adds the dropped folders and files to the
    /// Library: folders are scanned, files follow the same rules. It is handled here, so the
    /// window's play-on-drop does not also run.
    /// </summary>
    private void OnTrackListDrop(object? sender, DragEventArgs e)
    {
        var paths = (e.DataTransfer.TryGetFiles() ?? [])
            .Select(item => item.TryGetLocalPath())
            .OfType<string>()
            .ToArray();
        if (paths.Length == 0 || ViewModel is null) return;
        e.Handled = true;
        _ = AddAsync(paths);
    }

    /// <summary>A drop outside the track list opens the first file with a supported extension; folders and other files are ignored.</summary>
    private void OnDrop(object? sender, DragEventArgs e)
    {
        var path = (e.DataTransfer.TryGetFiles() ?? [])
            .OfType<IStorageFile>()
            .Select(file => file.TryGetLocalPath())
            .FirstOrDefault(local => local is not null && SupportedFiles.IsSupported(local));
        if (path is null) return;
        e.Handled = true;
        _ = OpenAsync(path);
    }

    private Task AddAsync(IReadOnlyList<string> paths) =>
        ViewModel is { } viewModel ? viewModel.TrackList.AddCommand.ExecuteAsync(paths) : Task.CompletedTask;

    private Task OpenAsync(string path) =>
        ViewModel is { } viewModel ? viewModel.OpenCommand.ExecuteAsync(path) : Task.CompletedTask;
}
