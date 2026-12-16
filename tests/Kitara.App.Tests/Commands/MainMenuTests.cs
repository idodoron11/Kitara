using System.Text;
using Kitara.App.Commands;
using Kitara.Platform;

namespace Kitara.App.Tests.Commands;

/// <summary>The main menu model: its order, what is dropped, and the <b>Hotkeys</b> its items show.</summary>
public sealed class MainMenuTests
{
    /// <summary>The model as text: one item per line, indented by depth, its <b>Hotkey</b> after a tab.</summary>
    private static string Describe(IReadOnlyList<MenuEntry> entries)
    {
        var text = new StringBuilder();
        void Write(IReadOnlyList<MenuEntry> items, int depth)
        {
            foreach (var item in items)
            {
                text.Append(' ', depth * 2).Append(item.Kind == MenuEntryKind.Separator ? "---" : item.Label);
                if (!item.IsEnabled) text.Append(" (greyed out)");
                if (item.Hotkey is { } hotkey) text.Append('\t').Append(hotkey);
                text.Append('\n');
                Write(item.Items, depth + 1);
            }
        }
        Write(entries, 0);
        return text.ToString();
    }

    private static IReadOnlyList<MenuEntry> Build(CommandDispatcher commands, params string[] actions) =>
        MainMenu.Build(commands.IsVisible, actions.Contains, FactoryHotkeys.For(HostOs.Windows));

    private static CommandDispatcher With(params string[] names)
    {
        var dispatcher = new CommandDispatcher();
        foreach (var name in names) dispatcher.Register(name, () => { });
        return dispatcher;
    }

    [Fact]
    public void The_full_tree_has_the_six_menus_in_order()
    {
        Assert.Equal(["File", "Edit", "View", "Controls", "Tools", "Help"], MainMenu.Tree.Select(m => m.Label));
    }

    [Fact]
    public void Every_command_leaf_names_a_catalogue_command_and_every_item_has_a_label()
    {
        IEnumerable<MenuEntry> All(IEnumerable<MenuEntry> items) => items.SelectMany(i => All(i.Items).Prepend(i));
        var leaves = All(MainMenu.Tree).ToList();

        Assert.All(leaves.Where(l => l.Kind == MenuEntryKind.Command), l => Assert.NotNull(CommandCatalogue.Find(l.Target!)));
        Assert.All(leaves.Where(l => l.Kind != MenuEntryKind.Separator), l => Assert.False(string.IsNullOrWhiteSpace(l.Label)));
    }

    [Fact]
    public void With_this_milestones_handlers_the_menu_matches_its_snapshot()
    {
        var commands = With(
            "FileOpenUrl", "FileScanNewMedia", "GeneralExitApplication", "EditSelectAll", "PlaybackPlayPause",
            "PlaybackStop", "PlaybackSkipBack", "ViewApplicationMinimise", "GeneralRestart");

        var menu = Build(commands, MainMenu.AddFilesToLibrary, MainMenu.SaveSettingsSnapshot, MainMenu.LoadSettingsSnapshot, MainMenu.UndoSettingsLoad);

        Assert.Equal(
            "File\n" +
            "  Open Stream…\n" +
            "  Add Files to Library…\n" +
            "  Scan Folders for New Files…\tInsert\n" +
            "  ---\n" +
            "  Exit\n" +
            "Edit\n" +
            "  Select All\tCtrl+A\n" +
            "View\n" +
            "  Import/Export\n" +
            "    Save Settings Snapshot…\n" +
            "    Load Settings Snapshot…\n" +
            "    Undo Settings Load\n" +
            "Controls\n" +
            "  Play/Pause\tCtrl+P\n" +
            "  Stop\tCtrl+S\n",
            Describe(menu));
    }

    [Fact]
    public void An_action_that_cannot_run_now_shows_greyed_out()
    {
        string[] actions = [MainMenu.SaveSettingsSnapshot, MainMenu.UndoSettingsLoad];

        var menu = MainMenu.Build(new CommandDispatcher().IsVisible, actions.Contains, FactoryHotkeys.For(HostOs.Windows), action => action != MainMenu.UndoSettingsLoad);

        Assert.Equal("View\n  Import/Export\n    Save Settings Snapshot…\n    Undo Settings Load (greyed out)\n", Describe(menu));
    }

    [Fact]
    public void Hidden_leaves_and_menus_left_empty_are_dropped()
    {
        Assert.Empty(Build(new CommandDispatcher()));
        Assert.Equal("Controls\n  Stop\tCtrl+S\n", Describe(Build(With("PlaybackStop"))));
    }

    [Fact]
    public void A_submenu_left_empty_is_dropped_and_one_with_a_visible_leaf_stays()
    {
        Assert.Equal("Edit\n  Select All\tCtrl+A\n", Describe(Build(With("EditSelectAll"))));
        Assert.Equal("File\n  New\n    New Playlist\n", Describe(Build(With("FileNewPlaylist"))));
    }

    [Fact]
    public void An_item_shows_the_macOS_hotkey_on_macOS()
    {
        var menu = MainMenu.Build(With("PlaybackStop").IsVisible, _ => false, FactoryHotkeys.For(HostOs.MacOS));

        Assert.Equal("Controls\n  Stop\tCmd+S\n", Describe(menu));
    }
}
