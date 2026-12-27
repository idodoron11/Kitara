namespace Kitara.App.Commands;

/// <summary>
/// The track list's context menu: what plays or queues the selected <b>Tracks</b>. Like the
/// <b>Main menu</b>, it shows only what works now.
/// </summary>
public static class TrackListMenu
{
    /// <summary>Queues the album of the first selected <b>Track</b>; a menu-only action.</summary>
    public const string QueueAlbumNext = "Tracks.QueueAlbumNext";

    /// <summary>The whole tree, before anything is dropped. Its labels are in Localisation/MenuLabels.resx.</summary>
    public static IReadOnlyList<MenuEntry> Tree { get; } =
    [
        MenuEntry.Command(CommandNames.PlaybackPlayNow, "Tracks.PlayNow"),
        MenuEntry.Command(CommandNames.PlaybackPlayNext, "Tracks.QueueNext"),
        MenuEntry.Command(CommandNames.PlaybackPlayLast, "Tracks.QueueLast"),
        MenuEntry.Command(CommandNames.PlaybackPlayAlbumNow, "Tracks.PlayAlbumNow"),
        MenuEntry.Action(QueueAlbumNext),
        MenuEntry.Command(CommandNames.PlaybackPlayAllInPanelShuffled, "Tracks.PlayShuffled"),
    ];

    /// <summary>
    /// The menu as it shows now (<see cref="MenuTree.Prune"/>); the album items are disabled unless
    /// <paramref name="hasAlbum"/>, which says whether the first selected Track names an album.
    /// </summary>
    public static IReadOnlyList<MenuEntry> Build(
        Func<string, bool> isCommandVisible,
        Func<string, bool> isActionVisible,
        bool hasAlbum,
        IReadOnlyList<HotkeyBinding> hotkeys) =>
        [.. MenuTree.Prune(Tree, isCommandVisible, _ => null, isActionVisible, _ => false, hotkeys)
            .Select(entry => entry.Target is QueueAlbumNext or CommandNames.PlaybackPlayAlbumNow ? entry with { IsEnabled = hasAlbum } : entry)];
}
