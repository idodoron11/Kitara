using Kitara.App.Commands;
using Kitara.Platform;

namespace Kitara.App.Tests.Commands;

/// <summary>The track list's context menu model.</summary>
public sealed class TrackListMenuTests
{
    [Fact]
    public void With_everything_working_it_holds_the_play_group_in_order()
    {
        var menu = TrackListMenu.Build(_ => true, _ => true, hasAlbum: true, DefaultHotkeys.For(HostOs.Windows));

        Assert.Equal(["Play Now", "Queue Next", "Queue Last", "Play Album Now", "Queue Album Next", "Play Shuffled"], menu.Select(entry => entry.Label));
        Assert.All(menu, entry => Assert.True(entry.IsEnabled));
        Assert.Equal(["Play Album Now", "Queue Album Next"], TrackListMenu.Build(_ => true, _ => true, hasAlbum: false, []).Where(entry => !entry.IsEnabled).Select(entry => entry.Label));
        Assert.All(menu.Where(entry => entry.Kind == MenuEntryKind.Command), entry => Assert.NotNull(CommandCatalogue.Find(entry.Target!)));
    }
}
