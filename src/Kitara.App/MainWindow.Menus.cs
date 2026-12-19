using Avalonia.Controls;
using Kitara.App.Commands;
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
    private readonly MenuFlyout _menu;
    private readonly MenuFlyout _quickMenu;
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
        _macMenu ??= new NativeMenu();
        MacMainMenu.Fill(_macMenu, BuildMenu(), RunAsync);
        if (!ReferenceEquals(NativeMenu.GetMenu(this), _macMenu)) NativeMenu.SetMenu(this, _macMenu);
    }

    /// <summary>The main menu as it shows now, with the <b>Hotkeys</b> in effect.</summary>
    private IReadOnlyList<MenuEntry> BuildMenu() =>
        MainMenu.Build(Commands.IsVisible, IsActionShown, Hotkeys());

    /// <summary>The Theme ▸ items of the <b>Quick menu</b> and the <b>Theme mode</b> each sets.</summary>
    private static readonly (string Action, ThemeMode Mode)[] ThemeChoices =
    [
        (QuickMenu.ThemeKitaraLight, ThemeMode.KitaraLight),
        (QuickMenu.ThemeKitaraDark, ThemeMode.KitaraDark),
        (QuickMenu.ThemeFollowSystem, ThemeMode.FollowSystem),
    ];

    /// <summary>The <b>Quick menu</b>'s Theme ▸ items, once the window has settings: each sets the <b>Theme mode</b>, which applies at once.</summary>
    private void RegisterThemeActions()
    {
        foreach (var (action, mode) in ThemeChoices)
        {
            _menuActions[action] = () =>
            {
                _settings?.Set(ThemeSettings.Mode, mode);
                return Task.CompletedTask;
            };
        }
    }

    /// <summary>Whether a Theme ▸ item is the <b>Theme mode</b> in effect.</summary>
    private bool IsThemeChoiceInEffect(string action) =>
        _settings is { } settings && ThemeChoices.Any(c => c.Action == action && c.Mode == settings.Get(ThemeSettings.Mode));

    /// <summary>
    /// A button's menu, filled afresh each time just before it opens, so it shows what works now.
    /// Items added in the flyout's Opening event are not shown, so the filling comes first. It drops
    /// down from the button's left edge.
    /// </summary>
    private sealed class RefillingMenuFlyout : MenuFlyout
    {
        private readonly Action _fill;

        public RefillingMenuFlyout(Action fill)
        {
            _fill = fill;
            Placement = PlacementMode.BottomEdgeAlignedLeft;
        }


        protected override bool ShowAtCore(Control placementTarget, bool showAtPointer = false)
        {
            _fill();
            return base.ShowAtCore(placementTarget, showAtPointer);
        }
    }

    private void FillMenu()
    {
        _menu.Items.Clear();
        foreach (var item in MenuItems.Build(BuildMenu(), RunAsync)) _menu.Items.Add(item);
    }

    private void FillQuickMenu()
    {
        _quickMenu.Items.Clear();
        var entries = QuickMenu.Build(Commands.IsVisible, IsActionShown, IsThemeChoiceInEffect, Hotkeys());
        foreach (var item in MenuItems.Build(entries, RunAsync)) _quickMenu.Items.Add(item);
    }

    private Task RunAsync(MenuEntry entry) => entry.Kind == MenuEntryKind.Action
        ? _menuActions[entry.Target!]()
        : Commands.RunAsync(entry.Target!);
}
