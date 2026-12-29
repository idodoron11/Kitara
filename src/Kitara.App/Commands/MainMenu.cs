using Avalonia.Controls;
using Kitara.App.Localisation;

namespace Kitara.App.Commands;

/// <summary>What a menu entry is.</summary>
public enum MenuEntryKind
{
    /// <summary>Runs a <b>Command</b>, named by <see cref="MenuEntry.Target"/>.</summary>
    Command,

    /// <summary>A menu-only action that has no <b>Command</b> (most open a dialog), named by <see cref="MenuEntry.Target"/>.</summary>
    Action,

    /// <summary>
    /// A menu-only action that is one choice of several; the menu ticks the choice in effect
    /// (<see cref="MenuEntry.IsChecked"/>).
    /// </summary>
    Choice,

    Submenu,
    Separator,
}

/// <summary>
/// One entry of a menu: a <b>Command</b> or menu-only action leaf with the <b>Hotkey</b> it shows,
/// a submenu, or a separator. <see cref="LabelKey"/> names its label in the menu labels resource:
/// the <b>Command</b> or action it runs, or "Menu." and the path of a submenu.
/// <see cref="IsChecked"/> is true for the <see cref="MenuEntryKind.Choice"/> in effect and for a
/// toggle <b>Command</b> or action (<see cref="IsToggle"/>) that is on: every menu shows a check mark then.
/// <see cref="IsEnabled"/> is false for an item that shows but cannot run now. <see cref="Group"/>
/// tells apart the choices of a submenu that has more than one set of them.
/// </summary>
public sealed record MenuEntry(
    MenuEntryKind Kind, string LabelKey, string? Target, IReadOnlyList<MenuEntry> Items, Hotkey? Hotkey = null,
    bool IsChecked = false, bool IsToggle = false, bool IsEnabled = true, string? Group = null)
{
    /// <summary>The check mark a menu item for this entry can have, on every OS.</summary>
    public MenuItemToggleType ToggleType =>
        Kind == MenuEntryKind.Choice ? MenuItemToggleType.Radio
        : IsToggle ? MenuItemToggleType.CheckBox
        : MenuItemToggleType.None;

    /// <summary>The label, in the current UI language; empty for a separator.</summary>
    public string Label => Kind == MenuEntryKind.Separator ? "" : Text ?? MenuLabels.ResourceManager.GetString(LabelKey, MenuLabels.Culture) ?? LabelKey;

    /// <summary>The label when it says more than a fixed text can, such as a <b>Track</b>'s name; null for the one <see cref="LabelKey"/> names.</summary>
    public string? Text { get; init; }

    public static MenuEntry Command(string command) => new(MenuEntryKind.Command, command, command, []);

    public static MenuEntry Action(string action) => new(MenuEntryKind.Action, action, action, []);

    /// <summary>A menu-only action that turns something on and off; the menu shows a check mark while it is on.</summary>
    public static MenuEntry Toggle(string action) => Action(action) with { IsToggle = true };

    /// <summary>
    /// A leaf that runs <paramref name="command"/> under a label of its own, not the
    /// <b>Command</b>'s main-menu label.
    /// </summary>
    public static MenuEntry Command(string command, string labelKey) => new(MenuEntryKind.Command, labelKey, command, []);

    /// <summary>A menu-only action that is one choice of several; the menu shows a tick on the choice in effect.</summary>
    /// <param name="group">Which set of choices it is of, in a submenu with several.</param>
    public static MenuEntry Choice(string action, string? group = null) => new(MenuEntryKind.Choice, action, action, [], Group: group);

    public static MenuEntry Submenu(string labelKey, params MenuEntry[] items) => new(MenuEntryKind.Submenu, labelKey, null, items);

    public static MenuEntry Separator { get; } = new(MenuEntryKind.Separator, "", null, []);

    /// <summary>
    /// Draws <paramref name="entries"/> as a view's items: each separator, submenu (with its
    /// children already drawn) and leaf as the view makes it. Every menu view walks the model here.
    /// </summary>
    public static IReadOnlyList<T> Map<T>(
        IReadOnlyList<MenuEntry> entries,
        Func<T> separator,
        Func<MenuEntry, IReadOnlyList<T>, T> submenu,
        Func<MenuEntry, T> leaf)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return [.. entries.Select(entry => entry.Kind switch
        {
            MenuEntryKind.Separator => separator(),
            MenuEntryKind.Submenu => submenu(entry, Map(entry.Items, separator, submenu, leaf)),
            _ => leaf(entry),
        })];
    }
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

    /// <summary>View ▸ Import/Export ▸ Save Settings Snapshot…: saves the <b>Preferences</b> to a file the user picks.</summary>
    public const string SaveSettingsSnapshot = "View.SaveSettingsSnapshot";

    /// <summary>View ▸ Import/Export ▸ Load Settings Snapshot…: replaces the <b>Preferences</b> with a picked snapshot's.</summary>
    public const string LoadSettingsSnapshot = "View.LoadSettingsSnapshot";

    /// <summary>View ▸ Import/Export ▸ Undo Settings Load: brings back the <b>Preferences</b> the last load replaced.</summary>
    public const string UndoSettingsLoad = "View.UndoSettingsLoad";

    /// <summary>Edit ▸ Undo ▸ Playing Tracks List: takes back the last change of the <b>Now Playing list</b>.</summary>
    public const string UndoNowPlayingList = "Edit.UndoNowPlayingList";

    /// <summary>Controls ▸ Crossfade: turns it on and off.</summary>
    public const string Crossfade = "Controls.Crossfade";

    // Controls ▸ Shuffle Settings: two sets of choices, what shuffle prefers and what it picks.
    public const string ShuffleRandomly = "Controls.ShuffleRandomly";
    public const string ShuffleHigherRatedFirst = "Controls.ShuffleHigherRatedFirst";
    public const string ShuffleRecentFirst = "Controls.ShuffleRecentFirst";
    public const string ShuffleSameArtist = "Controls.ShuffleSameArtist";
    public const string ShuffleDifferentArtist = "Controls.ShuffleDifferentArtist";
    public const string ShuffleIndividually = "Controls.ShuffleIndividually";
    public const string ShuffleByAlbum = "Controls.ShuffleByAlbum";
    private const string ShuffleModeGroup = "ShuffleMode";
    private const string ShuffleByGroup = "ShuffleBy";

    private static MenuEntry C(string command) => MenuEntry.Command(command);

    private static MenuEntry A(string action) => MenuEntry.Action(action);

    private static MenuEntry Sub(string labelKey, params MenuEntry[] items) => MenuEntry.Submenu(labelKey, items);

    private static readonly MenuEntry Sep = MenuEntry.Separator;

    /// <summary>The whole tree, before anything is dropped. Its labels are in Localisation/MenuLabels.resx, in the same order.</summary>
    public static IReadOnlyList<MenuEntry> Tree { get; } =
    [
        Sub("Menu.File",
            Sub("Menu.File.New",
                C("FileCreateLibrary"),
                C("FileNewPlaylist"),
                C("FileNewAutoPlaylist"),
                C("FileNewRadioPlaylist"),
                C("FileNewPlaylistFolder"),
                C("FileNewMusicFolder")),
            Sep,
            C("FileOpenUrl"),
            A("File.OpenLibrary"),
            A(AddFilesToLibrary),
            C(CommandNames.FileScanNewMedia),
            Sep,
            A("File.ImportFromITunes"),
            A("File.ImportPlaylists"),
            C("PlaylistExport"),
            Sep,
            A("File.BackUpLibrary"),
            A("File.CompressLibrary"),
            A("File.ReReferenceMusicFolder"),
            A("File.ShowLibraryStatistics"),
            Sep,
            C("DeviceSynchronise"),
            C("ToolsBurnCd"),
            Sep,
            C("GeneralActivateAutoShutdown"),
            Sep,
            C("GeneralExitApplication")),
        Sub("Menu.Edit",
            C("EditSelectAll"),
            C("EditCut"),
            C("EditCopy"),
            C("EditPaste"),
            Sep,
            C("EditCustomSearch"),
            A("Edit.FindNext"),
            Sep,
            C(CommandNames.EditPreferences),
            C("EditConfigureCustomTags"),
            Sub("Menu.Edit.Undo",
                A(UndoNowPlayingList))),
        Sub("Menu.View",
            A("View.MainPlayer"),
            C("ViewToggleLockDown"),
            C("ViewToggleMiniPlayer"),
            C("ViewToggleMicroPlayer"),
            Sep,
            A("View.ArrangePanels"),
            Sub("Menu.View.Skins",
                A("View.FindMoreSkins"),
                C("ViewSkinsToggleBorder"),
                A("View.AddSkin")),
            Sub("Menu.View.ImportExport",
                A(SaveSettingsSnapshot),
                A(LoadSettingsSnapshot),
                A(UndoSettingsLoad),
                Sep,
                A("View.ExportPanelArrangement"),
                A("View.ImportPanelArrangement")),
            Sep,
            C("ViewToggleVisualiser"),
            Sub("Menu.View.Visualiser",
                C("ViewVisualiserToggleFullScreen"),
                A("View.AddVisualiser")),
            Sub("Menu.View.ArtistPictures",
                A("View.ArtistPictureSettings"),
                A("View.ArtistPicturesLastFm"),
                A("View.ArtistPicturesBackdrops"),
                A("View.ArtistPicturesFlickr")),
            C("ViewJumpList"),
            Sep,
            C("GeneralReload")),
        Sub("Menu.Controls",
            C("PlaybackPreviousTrack"),
            C(CommandNames.PlaybackPlayPause),
            C("PlaybackStop"),
            C("PlaybackNextTrack"),
            C(CommandNames.PlaybackStopAfterCurrent),
            Sep,
            C(CommandNames.GeneralToggleEqualiser),
            C(CommandNames.ViewEqualiser),
            C("GeneralToggleDsp"),
            Sep,
            C(CommandNames.GeneralToggleRepeatMode),
            C(CommandNames.GeneralToggleShuffle),
            C("GeneralToggleScrobbling"),
            MenuEntry.Toggle(Crossfade),
            Sep,
            C("PlaybackToggleReplayGain"),
            C("PlaybackReplayGainSmart"),
            C("PlaybackReplayGainTrack"),
            C("PlaybackReplayGainAlbum"),
            Sep,
            C("PlaybackStartAutoDj"),
            Sep,
            Sub("Menu.Controls.PlaybackSpeed",
                C("PlaybackTempoReset")),
            Sub("Menu.Controls.ShuffleSettings",
                MenuEntry.Choice(ShuffleRandomly, ShuffleModeGroup),
                MenuEntry.Choice(ShuffleHigherRatedFirst, ShuffleModeGroup),
                MenuEntry.Choice(ShuffleRecentFirst, ShuffleModeGroup),
                MenuEntry.Choice(ShuffleSameArtist, ShuffleModeGroup),
                MenuEntry.Choice(ShuffleDifferentArtist, ShuffleModeGroup),
                Sep,
                MenuEntry.Choice(ShuffleIndividually, ShuffleByGroup),
                MenuEntry.Choice(ShuffleByAlbum, ShuffleByGroup))),
        Sub("Menu.Tools",
            C("ToolsAutoOrganise"),
            C("ToolsManageDuplicates"),
            C("ToolsConvertFormat"),
            C("ToolsRipCd"),
            C("ToolsAnalyseVolume"),
            C("ToolsUndoLevelVolume"),
            Sep,
            Sub("Menu.Tools.TaggingTools",
                A("Tools.ShowMissingTags"),
                A("Tools.ShowMissingArtwork"),
                A("Tools.ShowMissingLyrics"),
                Sub("Menu.Tools.TaggingTools.OtherEditingFilters",
                    A("Tools.FilterRecentlyAdded"),
                    A("Tools.FilterDeadLinks"),
                    A("Tools.FilterInconsistentAlbumTags"),
                    A("Tools.FilterInconsistentCapitalisation"),
                    A("Tools.FilterNoVolumeAnalysis"),
                    A("Tools.FilterSmallArtwork"),
                    A("Tools.FilterInconsistentSortTags")),
                Sep,
                C("ToolsAutoNumber"),
                C("ToolsAutoTagAlbum"),
                C("ToolsAutoTagAll"),
                A("Tools.IdentifyTrack"),
                C("ToolsAutoTagMissingPictures"),
                C("ToolsAutoTagMissingLyrics"),
                C("ToolsAutoTagInfer"),
                C("EditRemoveTags"),
                C("ToolsTagCapitalise"),
                C("ToolsTagSearchAndReplace"),
                C("ToolsTagResetPlayCount"),
                C("ToolsTagResetSkipCount"),
                C("ToolsSyncPlayCountLastFm"),
                C("ToolsSyncLastFmLovedTracks"),
                Sep,
                Sub("Menu.Tools.TaggingTools.Advanced",
                    A("Tools.SynchroniseTags"))),
            Sep,
            C("ToolsAlbumArtworkManager"),
            C("ToolsArtistThumbManager"),
            C("ToolsLocateMissingFiles"),
            C("ToolsRemoveDuplicates"),
            C("ToolsRemoveDeadLinks")),
        Sub("Menu.Help",
            A("Help.OnlineHelp"),
            A("Help.ViewErrorLog"),
            A("Help.ViewSettingsFile"),
            A("Help.ViewScrobbleLog"),
            Sep,
            A("Help.CheckForUpdates"),
            A("Help.OpenHomepage"),
            A("Help.OpenAppDataFolder"),
            Sep,
            A("Help.About")),
    ];

    /// <summary>The main menu as it shows now; see <see cref="MenuTree.Prune"/>.</summary>
    public static IReadOnlyList<MenuEntry> Build(
        Func<string, bool> isCommandVisible,
        Func<string, bool?> isCommandOn,
        Func<string, bool> isActionVisible,
        Func<string, bool> isActionChecked,
        IReadOnlyList<HotkeyBinding> hotkeys) =>
        MenuTree.Prune(Tree, isCommandVisible, isCommandOn, isActionVisible, isActionChecked, hotkeys);
}

/// <summary>How a menu tree shows now; shared by the <b>Main menu</b> and the <b>Quick menu</b>.</summary>
public static class MenuTree
{
    /// <summary><paramref name="tree"/> with the leaf that runs <paramref name="target"/>, if it has one, as <paramref name="change"/> makes it.</summary>
    public static IReadOnlyList<MenuEntry> With(IReadOnlyList<MenuEntry> tree, string target, Func<MenuEntry, MenuEntry> change) =>
    [
        .. tree.Select(entry => entry.Kind == MenuEntryKind.Submenu ? entry with { Items = With(entry.Items, target, change) }
            : entry.Target == target ? change(entry)
            : entry),
    ];

    /// <summary>
    /// <paramref name="tree"/> as it shows now: leaves whose <b>Command</b> or action cannot run now
    /// dropped, then submenus and menus left empty, and separators left at an edge or doubled. Each
    /// <b>Command</b> leaf shows the first key <b>Hotkey</b> bound to it and is checked if
    /// <paramref name="isCommandOn"/> says it is on (null: it is no toggle); each choice and toggle action is
    /// ticked if <paramref name="isActionChecked"/> says it is in effect.
    /// </summary>
    public static IReadOnlyList<MenuEntry> Prune(
        IReadOnlyList<MenuEntry> tree,
        Func<string, bool> isCommandVisible,
        Func<string, bool?> isCommandOn,
        Func<string, bool> isActionVisible,
        Func<string, bool> isActionChecked,
        IReadOnlyList<HotkeyBinding> hotkeys)
    {
        IReadOnlyList<MenuEntry> Kept(IReadOnlyList<MenuEntry> items)
        {
            var kept = new List<MenuEntry>();
            foreach (var item in items)
            {
                MenuEntry? shown = item.Kind switch
                {
                    MenuEntryKind.Command when isCommandVisible(item.Target!) => WithState(item) with { Hotkey = HotkeyOf(item.Target!) },
                    MenuEntryKind.Action when isActionVisible(item.Target!) => item with { IsChecked = item.IsToggle && isActionChecked(item.Target!) },
                    MenuEntryKind.Choice when isActionVisible(item.Target!) => item with { IsChecked = isActionChecked(item.Target!) },
                    MenuEntryKind.Submenu => Kept(item.Items) is { Count: > 0 } children ? item with { Items = children } : null,
                    MenuEntryKind.Separator when kept.Count > 0 && kept[^1].Kind != MenuEntryKind.Separator => item,
                    _ => null,
                };
                if (shown is not null) kept.Add(shown);
            }
            if (kept.Count > 0 && kept[^1].Kind == MenuEntryKind.Separator) kept.RemoveAt(kept.Count - 1);
            return kept;
        }

        MenuEntry WithState(MenuEntry item) => isCommandOn(item.Target!) is { } isOn ? item with { IsToggle = true, IsChecked = isOn } : item;

        Hotkey? HotkeyOf(string command) =>
            hotkeys.Where(b => b.Command == command && b.Hotkey.ToKeyGesture() is not null).Select(b => (Hotkey?)b.Hotkey).FirstOrDefault();

        return Kept(tree);
    }
}
