using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Kitara.App.Features.Messages;
using Kitara.App.Localisation;
using Kitara.Settings;

namespace Kitara.App.Features.Preferences;

/// <summary>
/// The Preferences dialog over a copy of the settings: the tabs with a visible setting, in their
/// fixed order, each page built on its first visit. Save (Enter) and Apply check every visited page
/// and put the copy in place; Close (Escape) asks first when the copy has changes. A change that
/// needs a restart turns Apply into a bold Restart, which saves and restarts Kitara. Ctrl+Tab and
/// Ctrl+Shift+Tab move between the tabs. Opened through <see cref="PreferencesDialog"/>.
/// </summary>
public sealed partial class PreferencesWindow : Window
{
    private readonly ISettingsStore _settings;
    private readonly IApplicationExit _exit;
    private readonly PreferencesEdit _edit;
    private readonly Dictionary<TabItem, IReadOnlyList<PreferencesSection>> _sections = [];
    private readonly HashSet<TabItem> _built = [];
    private bool _asking;
    private bool _closing;

    // For the XAML loader and previewer only.
    public PreferencesWindow()
    {
        InitializeComponent();
        _settings = null!;
        _exit = null!;
        _edit = null!;
    }

    /// <param name="onlyTab">When set, the dialog shows this tab alone.</param>
    /// <param name="startTab">The tab selected first, when it shows; else the first tab.</param>
    public PreferencesWindow(ISettingsStore settings, IReadOnlyList<PreferencesSection> sections, IApplicationExit exit, PreferencesTab? onlyTab, PreferencesTab startTab)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(sections);
        ArgumentNullException.ThrowIfNull(exit);
        InitializeComponent();
        _settings = settings;
        _exit = exit;
        _edit = new PreferencesEdit(settings.BeginEdit());
        _edit.Changed += (_, _) => ShowApplyOrRestart();

        foreach (var tab in Enum.GetValues<PreferencesTab>())
        {
            if (tab == PreferencesTab.None || (onlyTab is { } only && tab != only)) continue;
            var onTab = sections.Where(s => s.Tab == tab).ToList();
            if (!onTab.Any(s => s.IsVisible)) continue;
            var item = new TabItem { Header = TabName(tab), Tag = tab };
            _sections[item] = onTab;
            Tabs.Items.Add(item);
        }

        Tabs.SelectedItem = Tabs.Items.OfType<TabItem>().FirstOrDefault(i => (PreferencesTab)i.Tag! == startTab) ?? Tabs.Items.OfType<TabItem>().FirstOrDefault();
        if (Tabs.SelectedItem is TabItem first) Build(first);
        Tabs.SelectionChanged += OnTabSelected;
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);

        if (settings.Get(UiStateSettings.PreferencesWindowPosition) is { } position)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = new PixelPoint(position.X, position.Y);
        }
    }

    /// <summary>Raised when another tab is selected, with that tab.</summary>
    public event EventHandler<PreferencesTab>? TabChanged;

    /// <summary>The tab selected now.</summary>
    public PreferencesTab SelectedTab => Tabs.SelectedItem is TabItem { Tag: PreferencesTab tab } ? tab : PreferencesTab.None;

    private static string TabName(PreferencesTab tab) => tab switch
    {
        PreferencesTab.General => Strings.PreferencesTabGeneral,
        PreferencesTab.Layout1 => Strings.PreferencesTabLayout1,
        PreferencesTab.Layout2 => Strings.PreferencesTabLayout2,
        PreferencesTab.Hotkeys => Strings.PreferencesTabHotkeys,
        PreferencesTab.Player => Strings.PreferencesTabPlayer,
        PreferencesTab.NowPlaying => Strings.PreferencesTabNowPlaying,
        PreferencesTab.Library => Strings.PreferencesTabLibrary,
        PreferencesTab.Tags1 => Strings.PreferencesTabTags1,
        PreferencesTab.Tags2 => Strings.PreferencesTabTags2,
        PreferencesTab.SortingGrouping => Strings.PreferencesTabSortingGrouping,
        PreferencesTab.Internet => Strings.PreferencesTabInternet,
        PreferencesTab.CdRipping => Strings.PreferencesTabCdRipping,
        PreferencesTab.Tools => Strings.PreferencesTabTools,
        PreferencesTab.FileConverters => Strings.PreferencesTabFileConverters,
        PreferencesTab.Devices => Strings.PreferencesTabDevices,
        PreferencesTab.Plugins => Strings.PreferencesTabPlugins,
        _ => throw new ArgumentOutOfRangeException(nameof(tab)),
    };

    private void OnTabSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (e.Source != Tabs || Tabs.SelectedItem is not TabItem item) return;
        Build(item);
        TabChanged?.Invoke(this, SelectedTab);
    }

    /// <summary>
    /// Builds the tab's page on its first visit: its visible sections, one under another, with
    /// their labels in one shared column (<see cref="PreferencesSection.LabelledRow"/>).
    /// </summary>
    private void Build(TabItem item)
    {
        if (!_built.Add(item)) return;
        var page = new StackPanel { Spacing = 16 };
        Grid.SetIsSharedSizeScope(page, true);
        foreach (var section in _sections[item].Where(s => s.IsVisible)) page.Children.Add(section.Build(_edit));
        item.Content = new ScrollViewer { Content = page, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Tab || (e.KeyModifiers & ~KeyModifiers.Shift) != KeyModifiers.Control) return;
        e.Handled = true;
        var count = Tabs.ItemCount;
        if (count == 0) return;
        var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1;
        Tabs.SelectedIndex = (Tabs.SelectedIndex + step + count) % count;
    }

    /// <summary>Apply reads Restart, in bold, while a change in the copy needs a restart.</summary>
    private void ShowApplyOrRestart()
    {
        var restart = _edit.RequiresRestart;
        ApplyButton.Content = restart ? Strings.PreferencesRestart : Strings.PreferencesApply;
        ApplyButton.FontWeight = restart ? FontWeight.Bold : FontWeight.Normal;
    }

    /// <summary>
    /// Checks every visited page, in tab order, and puts the copy in place when all are valid.
    /// Otherwise the first tab with an invalid value is selected and nothing changes. Unvisited
    /// tabs are not checked: their values are the stored ones, which the user did not touch here.
    /// </summary>
    private bool TrySave()
    {
        foreach (var item in Tabs.Items.OfType<TabItem>().Where(_built.Contains))
        {
            if (_sections[item].Where(s => s.IsVisible).All(s => s.Validate())) continue;
            Tabs.SelectedItem = item;
            return false;
        }

        _edit.Commit();
        ShowApplyOrRestart();
        return true;
    }

    private void OnApplyClick(object? sender, RoutedEventArgs e)
    {
        var restart = _edit.RequiresRestart;
        if (!TrySave() || !restart) return;
        _settings.Save();
        _exit.Restart();
    }

    private void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        if (TrySave()) CloseNow();
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    /// <summary>
    /// Closing with changes asks whether to save them first: Yes saves (unless a value is invalid)
    /// and closes, No closes without saving, Cancel keeps the dialog open. When Kitara itself is
    /// exiting, the changes are dropped without asking.
    /// </summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel) return;
        if (!_closing && e.CloseReason != WindowCloseReason.ApplicationShutdown && _edit.HasChanges)
        {
            e.Cancel = true;
            if (!_asking) _ = AskToSaveAsync();
            return;
        }

        var position = Position;
        _settings.Set(UiStateSettings.PreferencesWindowPosition, new WindowPosition(position.X, position.Y));
    }

    private async Task AskToSaveAsync()
    {
        _asking = true;
        try
        {
            var answer = await MessageDialog.AskYesNoCancelAsync(this, Strings.PreferencesAmended);
            if (answer == MessageAnswer.No || (answer == MessageAnswer.Yes && TrySave())) CloseNow();
        }
        finally
        {
            _asking = false;
        }
    }

    private void CloseNow()
    {
        _closing = true;
        Close();
    }
}
