using Avalonia.Controls;
using Kitara.App.Features.Toolbar;
using Kitara.App.Frame;
using Kitara.App.Localisation;
using Kitara.Platform;

namespace Kitara.App;

// The header bar: its command buttons, hiding and showing it, and its button editor.
public sealed partial class MainWindow
{
    private HeaderBar? _headerBar;
    private IReadOnlyList<HeaderButton> _headerButtons = HeaderBarSettings.Buttons.Default;
    private bool _headerBarShown = HeaderBarSettings.Visible.Default;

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
}
