using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Kitara.App.Commands;

namespace Kitara.App.Tests.Commands;

/// <summary>The Playing Tracks panel's context menu: its items for what is selected.</summary>
public sealed class PlayingTracksMenuTests
{
    private static IReadOnlyList<MenuEntry> Build(PlayingTracksSelection selection) =>
        PlayingTracksMenu.Build(_ => true, _ => null, _ => true, selection, []);

    private static string[] Labels(IReadOnlyList<MenuEntry> menu) => [.. menu.Where(entry => entry.Kind != MenuEntryKind.Separator).Select(entry => entry.Label)];

    [Fact]
    public void What_needs_a_selection_or_a_queued_entry_shows_only_with_one()
    {
        Assert.Equal(["Show Upcoming Tracks", "List"], Labels(Build(new())));
        Assert.Equal(["Show Upcoming Tracks", "Skip Track", "List", "Remove"], Labels(Build(new() { Count = 2 })));
        var menu = Build(new() { Count = 1, HasQueued = true, WillPlay = true });
        Assert.Equal(["Show Upcoming Tracks", "Remove from Queue", "Skip Track", "Stop After Track", "List", "Remove"], Labels(menu));
        Assert.Equal("Delete", menu[^1].Hotkey.ToString());

        var list = menu.Single(entry => entry.Label == "List").Items;
        Assert.Equal(["Clear List", "Clear List Before Selected"], Labels(list));
        Assert.True(list[1].IsEnabled);
        Assert.False(Build(new()).Single(entry => entry.Label == "List").Items[1].IsEnabled);
    }

    [Fact]
    public void Skip_track_is_ticked_when_the_first_selected_is_skipped()
    {
        MenuEntry Skip(PlayingTracksSelection selection) => Build(selection).Single(entry => entry.Label == "Skip Track");
        Assert.Equal((MenuItemToggleType.CheckBox, false), (Skip(new() { Count = 2 }).ToggleType, Skip(new() { Count = 2 }).IsChecked));
        Assert.True(Skip(new() { Count = 2, IsSkipped = true }).IsChecked);
    }

    // On the UI thread: it makes a MenuItem, and on another thread that can take over the UI thread
    // while the app is set up for the next UI test. That test then never runs, and nothing reports it.
    [AvaloniaFact]
    public void Stop_after_track_is_ticked_while_set_and_names_the_track()
    {
        MenuEntry StopAfter(IReadOnlyList<MenuEntry> menu) => menu.Single(entry => entry.Target == PlayingTracksMenu.StopAfter);
        Assert.False(StopAfter(Build(new() { Count = 1 })).IsEnabled);
        var unset = StopAfter(Build(new() { Count = 1, WillPlay = true }));
        Assert.Equal((true, false, MenuItemToggleType.CheckBox), (unset.IsEnabled, unset.IsChecked, unset.ToggleType));

        var menu = Build(new() { StopsAfter = "A title with_more than 30 characters" });
        Assert.True(StopAfter(menu) is { IsEnabled: true, IsChecked: true });
        var title = menu[menu.ToList().IndexOf(StopAfter(menu)) + 1];
        Assert.Equal(("A title with_more than 30 cha…", false), (title.Label, title.IsEnabled));
        Assert.Equal("A title with__more than 30 cha…", ((MenuItem)MenuItems.Build([title], _ => Task.CompletedTask)[0]).Header); // no access key
    }
}
