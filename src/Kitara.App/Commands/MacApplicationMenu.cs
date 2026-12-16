using Avalonia.Controls;
using Avalonia.Input;
using Kitara.App.Localisation;

namespace Kitara.App.Commands;

/// <summary>
/// The items Kitara adds to the macOS application menu: Preferences… (Cmd+Comma) once its
/// <b>Command</b> has a handler. macOS's own Hide and Quit (Cmd+Q) follow them; there is no About
/// item yet.
/// </summary>
public static class MacApplicationMenu
{
    public static NativeMenu Build(CommandDispatcher commands)
    {
        var menu = new NativeMenu();
        if (commands.IsVisible(CommandNames.EditPreferences))
        {
            var preferences = new NativeMenuItem(MenuLabels.MacApp_Preferences) { Gesture = new KeyGesture(Key.OemComma, KeyModifiers.Meta) };
            preferences.Click += (_, _) => _ = commands.RunAsync(CommandNames.EditPreferences);
            menu.Items.Add(preferences);
        }
        return menu;
    }
}
