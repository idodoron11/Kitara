using System.Text;
using Kitara.App.Commands;
using Kitara.App.Theme;
using Kitara.Platform;

namespace Kitara.App.Tests.Commands;

/// <summary>
/// The <b>Quick menu</b> model: its order, what is dropped, the <b>Hotkeys</b> and the tick its
/// items show.
/// </summary>
public sealed class QuickMenuTests
{
    /// <summary>
    /// The model as text: one item per line, indented by depth, " (ticked)" on a ticked item, its
    /// <b>Hotkey</b> after a tab.
    /// </summary>
    private static string Describe(IReadOnlyList<MenuEntry> entries)
    {
        var text = new StringBuilder();
        void Write(IReadOnlyList<MenuEntry> items, int depth)
        {
            foreach (var item in items)
            {
                text.Append(' ', depth * 2).Append(item.Kind == MenuEntryKind.Separator ? "---" : item.Label);
                if (item.IsChecked) text.Append(" (ticked)");
                if (item.Hotkey is { } hotkey) text.Append('\t').Append(hotkey);
                text.Append('\n');
                Write(item.Items, depth + 1);
            }
        }
        Write(entries, 0);
        return text.ToString();
    }

    private static CommandDispatcher With(params string[] names)
    {
        var dispatcher = new CommandDispatcher();
        foreach (var name in names) dispatcher.Register(name, () => { });
        return dispatcher;
    }

    private static readonly string[] ThemeActions =
    [
        QuickMenu.ThemeAction(ThemeMode.KitaraLight),
        QuickMenu.ThemeAction(ThemeMode.KitaraDark),
        QuickMenu.ThemeAction(ThemeMode.FollowSystem),
    ];

    private static IReadOnlyList<MenuEntry> Build(CommandDispatcher commands, string[] actions, ThemeMode modeInEffect = ThemeMode.KitaraLight) =>
        QuickMenu.Build(commands.IsVisible, commands.IsOn, actions.Contains, modeInEffect, DefaultHotkeys.For(HostOs.Windows));

    [Fact]
    public void With_preferences_and_themes_working_it_holds_edit_preferences_and_the_theme_list_with_the_current_mode_ticked()
    {
        var menu = Build(With("EditPreferences"), ThemeActions, ThemeMode.KitaraDark);

        Assert.Equal(
            "Edit Preferences\tCtrl+O\n" +
            "Theme\n" +
            "  Kitara Light\n" +
            "  Kitara Dark (ticked)\n" +
            "  Follow system\n",
            Describe(menu));
    }

    [Fact]
    public void Once_every_item_works_it_follows_the_reference_order_with_its_two_separators()
    {
        var commands = With("EditPreferences", "ViewToggleMiniPlayer", "ViewToggleMicroPlayer", "ViewJumpList");

        var menu = Build(commands, ["View.ArrangePanels", .. ThemeActions], ThemeMode.KitaraLight);

        Assert.Equal(
            "Arrange Panels…\n" +
            "Edit Preferences\tCtrl+O\n" +
            "Theme\n" +
            "  Kitara Light (ticked)\n" +
            "  Kitara Dark\n" +
            "  Follow system\n" +
            "---\n" +
            "Switch to Mini Player\n" +
            "Switch to Compact Player\n" +
            "---\n" +
            "Show Now Playing Assistant\tAlt+J\n",
            Describe(menu));
    }

    [Fact]
    public void Every_command_leaf_names_a_catalogue_command_and_every_item_has_a_translatable_label()
    {
        IEnumerable<MenuEntry> All(IEnumerable<MenuEntry> items) => items.SelectMany(i => All(i.Items).Prepend(i));
        var entries = All(QuickMenu.Tree).ToList();

        Assert.All(
            entries.Where(l => l.Kind == MenuEntryKind.Command),
            l => Assert.NotNull(CommandCatalogue.Find(l.Target!)));
        Assert.All(entries.Where(l => l.Kind != MenuEntryKind.Separator), l => Assert.NotEqual(l.LabelKey, l.Label));
    }

    [Fact]
    public void Items_without_a_handler_are_hidden_and_no_separator_is_left_at_an_edge_or_doubled()
    {
        Assert.Empty(Build(new CommandDispatcher(), []));
        Assert.Equal("Show Now Playing Assistant\tAlt+J\n", Describe(Build(With("ViewJumpList"), [])));
        Assert.Equal(
            "Edit Preferences\tCtrl+O\n---\nShow Now Playing Assistant\tAlt+J\n",
            Describe(Build(With("EditPreferences", "ViewJumpList"), [])));
    }
}
