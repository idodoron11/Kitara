using Avalonia.Controls;
using Kitara.App.Commands;
using Kitara.Platform;

namespace Kitara.App;

// The main menu: the menu button's menu on Windows and Linux, the global menu bar on macOS.
public sealed partial class MainWindow
{
    private NativeMenu? _macMenu;
    private readonly Button _menuButton;
    private readonly MenuFlyout _menu;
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
}
