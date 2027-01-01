using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Kitara.App.Commands;
using Kitara.App.Features.NowPlaying;
using Kitara.App.Theme;
using Kitara.Platform;

namespace Kitara.App;

// The Main menu: the Title button's menu on Windows and Linux, the global menu bar on macOS. The
// Quick menu: the Menu button's menu on Windows and Linux; macOS has none.
public sealed partial class MainWindow
{
    private NativeMenu? _macMenu;
    private readonly Button _menuButton;
    private readonly Button _titleButton;

    /// <summary>
    /// The product's name on the <b>Title button</b>. It is the same in every UI language, so it is
    /// not a resource; the window title is the translatable app name.
    /// </summary>
    private const string ProductName = "Kitara";

    private readonly Dictionary<string, Func<Task>> _menuActions = new(StringComparer.Ordinal);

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
        if (_settings is null) return; // still being created: Settings' initialiser shows the menu
        _macMenu ??= new NativeMenu();
        MacMainMenu.Fill(_macMenu, BuildMenu(), RunAsync);
        if (!ReferenceEquals(NativeMenu.GetMenu(this), _macMenu)) NativeMenu.SetMenu(this, _macMenu);
    }

    /// <summary>The main menu as it shows now, with the <b>Hotkeys</b> in effect.</summary>
    private IReadOnlyList<MenuEntry> BuildMenu() =>
        MenuTree.With(MainMenu.Build(Commands.IsVisible, Commands.IsOn, IsActionShown, IsActionChecked, Hotkeys()), MainMenu.UndoNowPlayingList, WithLastChange);

    /// <summary>The item that undoes the last change of the <b>Now Playing list</b>: it names the change, and is disabled without one.</summary>
    private MenuEntry WithLastChange(MenuEntry item) => item with { Text = ViewModel?.PlayingTracks.LastChangeText, IsEnabled = ViewModel?.PlayingTracks.LastChangeText is not null };

    /// <summary>Whether the menu-only action is on, or the choice in effect of its set.</summary>
    private bool IsActionChecked(string action) => action == MainMenu.Crossfade
        ? _settings.Get(NowPlayingSettings.Crossfade)
        : ViewModel is { } viewModel && ShuffleChoice.Find(action)?.IsInEffect(viewModel.NowPlayingPreferences.ShuffleSettings) == true;

    /// <summary>The <b>Quick menu</b> as it shows now, with the <b>Hotkeys</b> and the <b>Theme mode</b> in effect.</summary>
    private IReadOnlyList<MenuEntry> BuildQuickMenu() =>
        QuickMenu.Build(Commands.IsVisible, Commands.IsOn, IsActionShown, _settings.Get(ThemeSettings.Mode), Hotkeys());

    /// <summary>
    /// The <b>Quick menu</b>'s Theme ▸ items: each sets its <b>Theme mode</b>, which applies at once.
    /// </summary>
    private void RegisterThemeActions()
    {
        foreach (var mode in QuickMenu.ThemeModes)
        {
            _menuActions[QuickMenu.ThemeAction(mode)] = () =>
            {
                _settings.Set(ThemeSettings.Mode, mode);
                return Task.CompletedTask;
            };
        }
    }

    /// <summary>The Controls ▸ Shuffle Settings items: each changes the shuffle settings, which apply at once.</summary>
    private void RegisterShuffleActions()
    {
        foreach (var choice in ShuffleChoice.All)
        {
            _menuActions[choice.Action] = () =>
            {
                if (ViewModel?.NowPlayingPreferences is { } preferences) preferences.SetShuffleSettings(choice.Choose(preferences.ShuffleSettings));
                return Task.CompletedTask;
            };
        }
    }

    /// <summary>
    /// Opens the track list's context menu for the selected Tracks: at the pointer over a row, or at
    /// the focused row when a key asks for it. Off the rows, or with nothing selected, the window's
    /// own context menu opens instead.
    /// </summary>
    private void OpenTrackListMenu(object? sender, ContextRequestedEventArgs e)
    {
        var atPointer = e.TryGetPosition(TrackList, out var point);
        if (atPointer && !TrackList.IsOnRow(point)) return;
        if (TrackList.SelectedTracks is not { FirstRow: >= 0 } selected) return;
        OpenMenu(e, TrackList, TrackList.MenuAnchor, TrackListMenu.Build(Commands.IsVisible, IsActionShown, selected.IsFirstOnAlbum, Hotkeys()));
    }

    /// <summary>Opens the Playing Tracks <b>Panel</b>'s context menu: at the pointer, or at the focused row when a key asks for it.</summary>
    private void OpenPlayingTracksMenu(object? sender, ContextRequestedEventArgs e) =>
        OpenMenu(e, PlayingTracks, PlayingTracks.MenuAnchor, PlayingTracksMenu.Build(Commands.IsVisible, Commands.IsOn, IsActionShown, PlayingTracks.SelectionForMenu(), Hotkeys()));

    /// <summary>Opens a context menu of <paramref name="entries"/> on <paramref name="list"/>: at the pointer, or under <paramref name="focusedRow"/> when a key asked for it.</summary>
    private void OpenMenu(ContextRequestedEventArgs e, Control list, Rect focusedRow, IReadOnlyList<MenuEntry> entries)
    {
        var menu = new ContextMenu();
        if (!e.TryGetPosition(list, out _))
        {
            menu.Placement = PlacementMode.BottomEdgeAlignedLeft;
            menu.PlacementRect = focusedRow;
        }

        foreach (var item in MenuItems.Build(entries, RunAsync)) menu.Items.Add(item);
        menu.Open(list);
        e.Handled = true;
    }

    /// <summary>
    /// A button's menu, built afresh each time just before it opens, so it shows what works now.
    /// Items added in the flyout's Opening event are not shown, so the filling comes first. It drops
    /// down from the button's left edge.
    /// </summary>
    private sealed class RefillingMenuFlyout : MenuFlyout
    {
        private readonly Func<IReadOnlyList<MenuEntry>> _build;
        private readonly Func<MenuEntry, Task> _run;

        public RefillingMenuFlyout(Func<IReadOnlyList<MenuEntry>> build, Func<MenuEntry, Task> run)
        {
            _build = build;
            _run = run;
            Placement = PlacementMode.BottomEdgeAlignedLeft;
        }

        protected override bool ShowAtCore(Control placementTarget, bool showAtPointer = false)
        {
            Items.Clear();
            foreach (var item in MenuItems.Build(_build(), _run)) Items.Add(item);
            return base.ShowAtCore(placementTarget, showAtPointer);
        }
    }

    private Task RunAsync(MenuEntry entry) => entry.Kind == MenuEntryKind.Command
        ? Commands.RunAsync(entry.Target!)
        : _menuActions[entry.Target!]();
}
