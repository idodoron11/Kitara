namespace Kitara.App.Commands;

/// <summary>What a menu entry is.</summary>
public enum MenuEntryKind
{
    /// <summary>Runs a <b>Command</b>, named by <see cref="MenuEntry.Target"/>.</summary>
    Command,

    /// <summary>A menu-only action that has no <b>Command</b> (most open a dialog), named by <see cref="MenuEntry.Target"/>.</summary>
    Action,

    Submenu,
    Separator,
}

/// <summary>
/// One entry of the main menu: a <b>Command</b> or menu-only action leaf with the <b>Hotkey</b> it
/// shows, a submenu, or a separator.
/// </summary>
public sealed record MenuEntry(MenuEntryKind Kind, string Label, string? Target, IReadOnlyList<MenuEntry> Items, Hotkey? Hotkey = null)
{
    public static MenuEntry Command(string label, string command) => new(MenuEntryKind.Command, label, command, []);

    public static MenuEntry Action(string label, string action) => new(MenuEntryKind.Action, label, action, []);

    public static MenuEntry Submenu(string label, params MenuEntry[] items) => new(MenuEntryKind.Submenu, label, null, items);

    public static MenuEntry Separator { get; } = new(MenuEntryKind.Separator, "", null, []);
}

/// <summary>
/// The main menu: File, Edit, View, Controls, Tools and Help, each in the reference build's order
/// (entries whose place the reference does not fix are placed by meaning). Leaves point to
/// <b>Commands</b> or to menu-only actions. <see cref="Build"/> keeps only what works now: a leaf
/// whose <b>Command</b> or action has no handler is dropped, and so is a submenu or menu left empty.
/// </summary>
public static class MainMenu
{
    /// <summary>File ▸ Add Files to Library…: picks files and adds them to the <b>Library</b>.</summary>
    public const string AddFilesToLibrary = "File.AddFilesToLibrary";

    private static MenuEntry C(string label, string command) => MenuEntry.Command(label, command);

    private static MenuEntry A(string label, string action) => MenuEntry.Action(label, action);

    private static MenuEntry Sub(string label, params MenuEntry[] items) => MenuEntry.Submenu(label, items);

    private static readonly MenuEntry Sep = MenuEntry.Separator;

    /// <summary>The whole tree, before anything is dropped.</summary>
    public static IReadOnlyList<MenuEntry> Tree { get; } =
    [
        Sub("File",
            Sub("New",
                C("Create New Library…", "FileCreateLibrary"),
                C("New Playlist", "FileNewPlaylist"),
                C("New Auto Playlist", "FileNewAutoPlaylist"),
                C("New Playlist Mixer", "FileNewRadioPlaylist"),
                C("New Playlist Folder", "FileNewPlaylistFolder"),
                C("New Web Folder", "FileNewMusicFolder")),
            Sep,
            C("Open Stream…", "FileOpenUrl"),
            A("Open Library…", "File.OpenLibrary"),
            A("Add Files to Library…", AddFilesToLibrary),
            C("Scan Folders for New Files…", "FileScanNewMedia"),
            Sep,
            A("Import from iTunes…", "File.ImportFromITunes"),
            A("Import Playlists…", "File.ImportPlaylists"),
            C("Export Playlist…", "PlaylistExport"),
            Sep,
            A("Back Up Library…", "File.BackUpLibrary"),
            A("Compress Library", "File.CompressLibrary"),
            A("Re-reference Music Folder…", "File.ReReferenceMusicFolder"),
            A("Show Library Statistics…", "File.ShowLibraryStatistics"),
            Sep,
            C("Synchronise Device", "DeviceSynchronise"),
            C("Burn Disc…", "ToolsBurnCd"),
            Sep,
            C("Activate Auto-Shutdown…", "GeneralActivateAutoShutdown"),
            Sep,
            C("Exit", "GeneralExitApplication")),
        Sub("Edit",
            C("Select All", "EditSelectAll"),
            C("Cut", "EditCut"),
            C("Copy Tags", "EditCopy"),
            C("Paste", "EditPaste"),
            Sep,
            C("Find", "EditCustomSearch"),
            A("Find Next", "Edit.FindNext"),
            Sep,
            C("Edit Preferences", "EditPreferences"),
            C("Configure Custom Tags…", "EditConfigureCustomTags")),
        Sub("View",
            A("Main Player", "View.MainPlayer"),
            C("Main Player (Locked Down)", "ViewToggleLockDown"),
            C("Mini Player", "ViewToggleMiniPlayer"),
            C("Compact Player", "ViewToggleMicroPlayer"),
            Sep,
            A("Arrange Panels…", "View.ArrangePanels"),
            Sub("Skins",
                A("Find More Skins…", "View.FindMoreSkins"),
                C("Skinned Window Border", "ViewSkinsToggleBorder"),
                A("Add Skin…", "View.AddSkin")),
            Sub("Import/Export",
                A("Save Settings Snapshot…", "View.SaveSettingsSnapshot"),
                A("Load Settings Snapshot…", "View.LoadSettingsSnapshot"),
                A("Undo Settings Load", "View.UndoSettingsLoad"),
                Sep,
                A("Export Panel Arrangement…", "View.ExportPanelArrangement"),
                A("Import Panel Arrangement…", "View.ImportPanelArrangement")),
            Sep,
            C("Start Visualiser", "ViewToggleVisualiser"),
            Sub("Visualiser",
                C("Full Screen", "ViewVisualiserToggleFullScreen"),
                A("Add Visualiser…", "View.AddVisualiser")),
            Sub("Artist Pictures",
                A("Settings…", "View.ArtistPictureSettings"),
                A("Use Last.fm", "View.ArtistPicturesLastFm"),
                A("Use Home Theater Backdrops", "View.ArtistPicturesBackdrops"),
                A("Use Flickr", "View.ArtistPicturesFlickr")),
            C("Now Playing Assistant", "ViewJumpList"),
            Sep,
            C("Refresh", "GeneralReload")),
        Sub("Controls",
            C("Previous Track", "PlaybackPreviousTrack"),
            C("Play/Pause", "PlaybackPlayPause"),
            C("Stop", "PlaybackStop"),
            C("Next Track", "PlaybackNextTrack"),
            C("Stop After Current", "PlaybackStopAfterCurrent"),
            Sep,
            C("Equaliser", "GeneralToggleEqualiser"),
            C("DSP Effects", "GeneralToggleDsp"),
            Sep,
            C("Repeat", "GeneralToggleRepeatMode"),
            C("Shuffle", "GeneralToggleShuffle"),
            C("Scrobble", "GeneralToggleScrobbling"),
            A("Crossfade", "Controls.Crossfade"),
            Sep,
            C("Volume Levelling Off", "PlaybackToggleReplayGain"),
            C("Smart Gain", "PlaybackReplayGainSmart"),
            C("Track Gain", "PlaybackReplayGainTrack"),
            C("Album Gain", "PlaybackReplayGainAlbum"),
            Sep,
            C("Start Auto-DJ", "PlaybackStartAutoDj"),
            Sep,
            Sub("Playback Speed",
                C("Normal", "PlaybackTempoReset")),
            Sub("Shuffle Settings",
                A("Higher Rated Tracks First", "Controls.ShuffleHigherRatedFirst"),
                A("Recent Tracks First", "Controls.ShuffleRecentFirst"),
                A("Play Tracks Individually", "Controls.ShuffleIndividually"),
                A("Play Tracks by Album", "Controls.ShuffleByAlbum"),
                A("Play Tracks by Grouping", "Controls.ShuffleByGrouping"))),
        Sub("Tools",
            C("Organise Files", "ToolsAutoOrganise"),
            C("Manage Duplicates", "ToolsManageDuplicates"),
            C("Convert Format", "ToolsConvertFormat"),
            C("Rip CD", "ToolsRipCd"),
            C("Analyse Volume", "ToolsAnalyseVolume"),
            C("Restore Original Volume", "ToolsUndoLevelVolume"),
            Sep,
            Sub("Tagging Tools",
                A("Show Files with Missing Tags", "Tools.ShowMissingTags"),
                A("Show Files with Missing Artwork", "Tools.ShowMissingArtwork"),
                A("Show Files with Missing Lyrics", "Tools.ShowMissingLyrics"),
                Sub("Other Editing Filters",
                    A("Recently Added", "Tools.FilterRecentlyAdded"),
                    A("Dead Links", "Tools.FilterDeadLinks"),
                    A("Inconsistent Album Tags", "Tools.FilterInconsistentAlbumTags"),
                    A("Inconsistent Capitalisation", "Tools.FilterInconsistentCapitalisation"),
                    A("No Volume Analysis", "Tools.FilterNoVolumeAnalysis"),
                    A("Small Artwork", "Tools.FilterSmallArtwork"),
                    A("Inconsistent Sort Tags", "Tools.FilterInconsistentSortTags")),
                Sep,
                C("Renumber Tracks", "ToolsAutoNumber"),
                C("Auto-Tag by Album", "ToolsAutoTagAlbum"),
                C("Auto-Tag by Track", "ToolsAutoTagAll"),
                A("Identify Track and Update Tags", "Tools.IdentifyTrack"),
                C("Update Missing Artwork", "ToolsAutoTagMissingPictures"),
                C("Update Missing Lyrics", "ToolsAutoTagMissingLyrics"),
                C("Infer Tags from File Name", "ToolsAutoTagInfer"),
                C("Remove Tags", "EditRemoveTags"),
                C("Capitalise", "ToolsTagCapitalise"),
                C("Search and Replace", "ToolsTagSearchAndReplace"),
                C("Reset Play Count", "ToolsTagResetPlayCount"),
                C("Reset Skip Count", "ToolsTagResetSkipCount"),
                C("Sync Play Counts with Last.fm", "ToolsSyncPlayCountLastFm"),
                C("Sync Loved Tracks with Last.fm", "ToolsSyncLastFmLovedTracks"),
                Sep,
                Sub("Advanced",
                    A("Synchronise Tags…", "Tools.SynchroniseTags"))),
            Sep,
            C("Album Artwork Manager", "ToolsAlbumArtworkManager"),
            C("Artist Thumbnail Manager", "ToolsArtistThumbManager"),
            C("Locate Missing Files", "ToolsLocateMissingFiles"),
            C("Remove Duplicates", "ToolsRemoveDuplicates"),
            C("Remove Dead Links", "ToolsRemoveDeadLinks")),
        Sub("Help",
            A("Online Help", "Help.OnlineHelp"),
            A("View Error Log", "Help.ViewErrorLog"),
            A("View Settings File", "Help.ViewSettingsFile"),
            A("View Last.fm Scrobble Log", "Help.ViewScrobbleLog"),
            Sep,
            A("Check for Updates", "Help.CheckForUpdates"),
            A("Open Homepage", "Help.OpenHomepage"),
            A("Open App Data Folder", "Help.OpenAppDataFolder"),
            Sep,
            A("About", "Help.About")),
    ];

    /// <summary>
    /// The menu as it shows now: leaves whose <b>Command</b> or action has no handler dropped, then
    /// submenus and menus left empty, and separators left at an edge or doubled. Each
    /// <b>Command</b> leaf shows the first key <b>Hotkey</b> bound to it.
    /// </summary>
    public static IReadOnlyList<MenuEntry> Build(
        Func<string, bool> isCommandVisible,
        Func<string, bool> isActionVisible,
        IReadOnlyList<HotkeyBinding> hotkeys)
    {
        IReadOnlyList<MenuEntry> Prune(IReadOnlyList<MenuEntry> items)
        {
            var kept = new List<MenuEntry>();
            foreach (var item in items)
            {
                MenuEntry? shown = item.Kind switch
                {
                    MenuEntryKind.Command when isCommandVisible(item.Target!) => item with { Hotkey = HotkeyOf(item.Target!) },
                    MenuEntryKind.Action when isActionVisible(item.Target!) => item,
                    MenuEntryKind.Submenu => Prune(item.Items) is { Count: > 0 } children ? item with { Items = children } : null,
                    MenuEntryKind.Separator when kept.Count > 0 && kept[^1].Kind != MenuEntryKind.Separator => item,
                    _ => null,
                };
                if (shown is not null) kept.Add(shown);
            }
            if (kept.Count > 0 && kept[^1].Kind == MenuEntryKind.Separator) kept.RemoveAt(kept.Count - 1);
            return kept;
        }

        Hotkey? HotkeyOf(string command) =>
            hotkeys.Where(b => b.Command == command && b.Hotkey.ToKeyGesture() is not null).Select(b => (Hotkey?)b.Hotkey).FirstOrDefault();

        return Prune(Tree);
    }
}
