using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Kitara.App.Commands;
using IconControl = Kitara.App.Controls.Icon;
using Kitara.App.Controls.TrackList;
using Kitara.App.Frame;
using Kitara.App.Localisation;
using Kitara.Platform;
using Kitara.Settings;

namespace Kitara.App;

public sealed partial class MainWindow : Window
{
    private HostOs _hostOs;

    public MainWindow()
    {
        InitializeComponent();
        _menuButton = new Button
        {
            Name = "MenuButton",
            Classes = { "menuButton" },
            Content = new IconControl { [!IconControl.DataProperty] = this.GetResourceObservable("Icon.Menu").ToBinding() },
            Flyout = new RefillingMenuFlyout(BuildQuickMenu, RunAsync),
        };
        ToolTip.SetTip(_menuButton, Strings.MenuButtonTip);
        _titleButton = new Button
        {
            Name = "TitleButton",
            Classes = { "titleButton" },
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new TextBlock { Text = ProductName, VerticalAlignment = VerticalAlignment.Center },
                    new IconControl { [!IconControl.DataProperty] = this.GetResourceObservable("Icon.ChevronDown").ToBinding() },
                },
            },
            Flyout = new RefillingMenuFlyout(BuildMenu, RunAsync),
        };
        ToolTip.SetTip(_titleButton, Strings.TitleButtonTip);
        RegisterCommands();
        ContextMenu = WindowContextMenu();
        TrackList.ContextRequested += OpenTrackListMenu;
        PlayingTracks.ContextRequested += OpenPlayingTracksMenu;
        SetUpPlayingTracksColumn();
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

    /// <summary>What the lists poke while they scroll (the composition root gives Platform's); does nothing by default.</summary>
    public IScrollWake ScrollWake
    {
        get => TrackList.Wake;
        init => TrackList.Wake = PlayingTracks.Wake = value;
    }

    /// <summary>
    /// The OS whose window frame, menu and <b>Hotkeys</b> are used (defaults to the running OS;
    /// tests pick one). Windows: the client area is extended, Avalonia draws only minimise, maximise
    /// and close, and the header bar with the <b>Menu button</b> and <b>Title button</b> is the
    /// caption row; while the header bar is hidden, the OS draws its own title bar. macOS: the native
    /// caption bar with traffic lights (dark, because the window is Dark) and, while it has a command button, the header bar under
    /// it, with neither menu control and no <b>Quick menu</b>; the <b>Main menu</b> is the global menu bar
    /// and the bundle supplies the name in it. Linux: the window manager's decorations, with the
    /// header bar and its two buttons under them.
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
            if (_headerBar.Child is DockPanel dock) dock.Children.RemoveAll([_menuButton, _titleButton]);
        }
        _headerBar = new HeaderBar(Commands, os == HostOs.MacOS ? [] : [_menuButton, _titleButton]) { Buttons = _headerButtons };
        _headerBar.ConfigureRequested += (_, _) => _ = ConfigureToolbarAsync();
        _headerBar.ContentChanged += (_, _) => UpdateHeaderBarVisibility();
        DockPanel.SetDock(_headerBar, Dock.Top);
        Frame.Children.Insert(0, _headerBar);
        ShowHeaderBar(_headerBarShown);
        ShowMacMenu();
    }

    /// <summary>How the exit and restart <b>Commands</b> end Kitara (the composition root gives the desktop's).</summary>
    public IApplicationExit ApplicationExit { get; init; } = new CloseWindowExit();

    /// <summary>Until the composition root gives one: exiting or restarting shuts the application down, with no new start.</summary>
    private sealed class CloseWindowExit : IApplicationExit
    {
        public void Exit() => (Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.TryShutdown();

        public void Restart() => Exit();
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
            RegisterThemeActions();
            ShowHeaderButtons(value.Get(HeaderBarSettings.Buttons));
            ShowHeaderBar(value.Get(HeaderBarSettings.Visible));
            PlayingTracksColumn.Width = new GridLength(value.Get(UiStateSettings.PlayingTracksWidth));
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
        StorePlayingTracksWidth(); // also what the splitter's keys changed
        FollowToggles(null);
        base.OnClosed(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty && WindowState != WindowState.Minimized) _stateBeforeMinimise = WindowState;
        if (change.Property == FontSizeProperty || change.Property == FontFamilyProperty) ApplyMetrics();
    }

    /// <summary>Sizes follow the UI font, so each OS's font and a larger font size fit.</summary>
    private void ApplyMetrics()
    {
        var metrics = FrameMetrics.Measure(FontFamily, FontSize);
        metrics.ApplyTo(Resources);
        ExtendClientAreaTitleBarHeightHint = metrics.CaptionHeight;
    }
}
