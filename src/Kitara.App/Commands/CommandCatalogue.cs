using Kitara.App.Localisation;

namespace Kitara.App.Commands;

/// <summary>The group a <b>Command</b> is listed under in the Hotkeys list (the prefix of its label).</summary>
public enum CommandGroup
{
    Edit,
    File,
    General,
    Multimedia,
    NowPlayingList,
    Playback,
    Player,
    Rating,
    SendTo,
    Tabs,
    Tools,
    View,
    Web,
}

/// <summary>
/// One <b>Command</b>: its stable name (the key stored in settings, never a number), its group,
/// whether it can take a <b>Hotkey</b>, whether it makes sense as a global <b>Hotkey</b>, whether
/// it is an on/off toggle a button can show the state of, and whether it belongs to a
/// <b>Dropped</b> feature (it then never runs).
/// </summary>
public sealed record CommandInfo(
    string Name,
    CommandGroup Group,
    bool IsAssignable,
    bool MayBeGlobal,
    bool IsToggle,
    bool IsDropped = false)
{
    /// <summary>
    /// The label the Hotkeys list and the button picker show, in the current UI language: the
    /// group, a colon and the action ("Playback: Play/Pause"). Kept in the command labels resource,
    /// under the <b>Command</b>'s name.
    /// </summary>
    public string Label => CommandLabels.ResourceManager.GetString(Name, CommandLabels.Culture) ?? Name;
}

/// <summary>
/// The names of the <b>Commands</b> that more than one place runs, registers or binds by name, so
/// each name is written once.
/// </summary>
public static class CommandNames
{
    public const string EditPreferences = nameof(EditPreferences);
    public const string FileScanNewMedia = nameof(FileScanNewMedia);
    public const string GeneralToggleEqualiser = nameof(GeneralToggleEqualiser);
    public const string GeneralToggleRepeatMode = nameof(GeneralToggleRepeatMode);
    public const string GeneralToggleShuffle = nameof(GeneralToggleShuffle);
    public const string NowPlayingListClear = nameof(NowPlayingListClear);
    public const string NowPlayingListClearBefore = nameof(NowPlayingListClearBefore);
    public const string PlaybackPlayAlbumNow = nameof(PlaybackPlayAlbumNow);
    public const string PlaybackPlayAllInPanelShuffled = nameof(PlaybackPlayAllInPanelShuffled);
    public const string PlaybackPlayLast = nameof(PlaybackPlayLast);
    public const string PlaybackPlayNext = nameof(PlaybackPlayNext);
    public const string PlaybackPlayNow = nameof(PlaybackPlayNow);
    public const string PlaybackPlayPause = nameof(PlaybackPlayPause);
    public const string PlaybackStopAfterCurrent = nameof(PlaybackStopAfterCurrent);
    public const string PlaybackToggleSkip = nameof(PlaybackToggleSkip);
    public const string ViewEqualiser = nameof(ViewEqualiser);
    public const string ViewJumpList = nameof(ViewJumpList);
    public const string ViewToggleMicroPlayer = nameof(ViewToggleMicroPlayer);
    public const string ViewToggleShowUpcomingTracks = nameof(ViewToggleShowUpcomingTracks);
    public const string ViewToggleMiniPlayer = nameof(ViewToggleMiniPlayer);
}

/// <summary>
/// Every <b>Command</b>, in the order of the reference build's command enumeration. A
/// <b>Command</b> exists here whether or not its feature is built; it shows in menus, the Hotkeys
/// list and the button picker only once a handler is registered with a <see cref="CommandDispatcher"/>.
/// </summary>
public static class CommandCatalogue
{
    [Flags]
    private enum F
    {
        None = 0,
        /// <summary>Has no action label in the Hotkeys list, so it cannot take a Hotkey.</summary>
        Internal = 1,
        /// <summary>Makes sense as a global Hotkey.</summary>
        Global = 2,
        /// <summary>An on/off toggle whose state a header-bar button shows.</summary>
        Toggle = 4,
    }

    private static CommandInfo C(string name, CommandGroup group, F flags = F.None) =>
        new(name, group, !flags.HasFlag(F.Internal), flags.HasFlag(F.Global), flags.HasFlag(F.Toggle));

    // One command per half star, 0 to 5: RatingSelectedFiles0, RatingSelectedFiles05, ... RatingSelectedFiles5.
    private static IEnumerable<CommandInfo> Ratings(string prefix, F flags) =>
        new[] { "0", "05", "1", "15", "2", "25", "3", "35", "4", "45", "5" }
            .Select(suffix => C(prefix + suffix, CommandGroup.Rating, flags));

    private static IEnumerable<CommandInfo> Numbered(int count, Func<int, CommandInfo> make) =>
        Enumerable.Range(0, count).Select(make);

    public static IReadOnlyList<CommandInfo> All { get; } =
    [
        .. Ratings("RatingSelectedFiles", F.None),
        .. Ratings("RatingNowPlaying", F.Global),
        C("EditSelectAll", CommandGroup.Edit),
        C("EditClickedColumn", CommandGroup.Edit),
        C("EditProperties", CommandGroup.Edit),
        C("EditPropertiesPlaying", CommandGroup.Edit, F.Global),
        C("EditReopen", CommandGroup.Edit, F.Internal),
        C("EditSave", CommandGroup.Edit),
        C("EditSaveGotoNext", CommandGroup.Edit),
        C("EditUndo", CommandGroup.Edit),
        C("EditOpenTagInspector", CommandGroup.Edit),
        C("EditCustomSearch", CommandGroup.Edit),
        C("EditHighlightingRules", CommandGroup.Edit),
        C(CommandNames.EditPreferences, CommandGroup.Edit),
        C("EditTimestamp", CommandGroup.Edit),
        C("EditConfigureCustomTags", CommandGroup.Edit),
        C("EditCut", CommandGroup.Edit, F.Internal),
        C("EditCopy", CommandGroup.Edit),
        C("EditCopyAll", CommandGroup.Edit),
        C("EditPaste", CommandGroup.Edit),
        C("EditCropSelectedFiles", CommandGroup.Edit),
        C("EditToggleMarkNoLyrics", CommandGroup.Edit),
        C(CommandNames.FileScanNewMedia, CommandGroup.File),
        C("GeneralReloadHard", CommandGroup.File),
        C("ToolsRescan", CommandGroup.File),
        C("FileOpenUrl", CommandGroup.File),
        C("GeneralResetFilters", CommandGroup.General),
        C("GeneralGoBack", CommandGroup.General),
        C("GeneralGoForward", CommandGroup.General),
        C("GeneralGotoSearch", CommandGroup.General, F.Global),
        C("GeneralGotoNowPlayingTrack", CommandGroup.General, F.Global),
        C("GeneralLocateInCurrentNowPlayingTrack", CommandGroup.General),
        C("GeneralLocateSelectedTrack", CommandGroup.General),
        C("FileOpenWindowsExplorer", CommandGroup.General),
        C("GeneralLocateInComputerSelectedTrack", CommandGroup.General),
        C("GeneralReload", CommandGroup.General),
        C("GeneralRefreshSmartPlaylist", CommandGroup.General, F.Internal),
        C("GeneralRestart", CommandGroup.General),
        C("GeneralExitApplication", CommandGroup.General, F.Global),
        C("GeneralActivateAutoShutdown", CommandGroup.General),
        C("GeneralToggleSearchScope", CommandGroup.General),
        C("MultiMediaNext", CommandGroup.Multimedia, F.Global),
        C("MultiMediaPlayPause", CommandGroup.Multimedia, F.Global),
        C("MultiMediaPrevious", CommandGroup.Multimedia, F.Global),
        C("MultiMediaStop", CommandGroup.Multimedia, F.Global),
        C("NowPlayingBookmark", CommandGroup.NowPlayingList, F.Global),
        C(CommandNames.NowPlayingListClear, CommandGroup.NowPlayingList),
        C(CommandNames.NowPlayingListClearBefore, CommandGroup.NowPlayingList),
        C("NowPlayingListSave", CommandGroup.NowPlayingList),
        C("PlaybackNextTrack", CommandGroup.Playback, F.Global),
        C("PlaybackJumpToRandom", CommandGroup.Playback, F.Global),
        C("PlaybackNextAlbum", CommandGroup.Playback, F.Global),
        C(CommandNames.PlaybackPlayPause, CommandGroup.Playback, F.Global),
        C("PlaybackPreviousTrack", CommandGroup.Playback, F.Global),
        C("PlaybackPreviousAlbum", CommandGroup.Playback, F.Global),
        C("PlaybackSkipBack", CommandGroup.Playback, F.Global),
        C("PlaybackSkipForward", CommandGroup.Playback, F.Global),
        C("PlaybackMediumSkipBack", CommandGroup.Playback, F.Global),
        C("PlaybackMediumSkipForward", CommandGroup.Playback, F.Global),
        C("PlaybackLargeSkipBack", CommandGroup.Playback, F.Global),
        C("PlaybackLargeSkipForward", CommandGroup.Playback, F.Global),
        C("PlaybackStop", CommandGroup.Playback, F.Global),
        C(CommandNames.PlaybackStopAfterCurrent, CommandGroup.Playback, F.Global | F.Toggle),
        C(CommandNames.PlaybackPlayNow, CommandGroup.Playback),
        C(CommandNames.PlaybackPlayAlbumNow, CommandGroup.Playback),
        C(CommandNames.PlaybackPlayNext, CommandGroup.Playback),
        C(CommandNames.PlaybackPlayLast, CommandGroup.Playback),
        C(CommandNames.PlaybackToggleSkip, CommandGroup.Playback),
        C("PlaybackStartAutoDj", CommandGroup.Playback, F.Global),
        C("PlaybackPlayAllShuffled", CommandGroup.Playback, F.Global),
        C(CommandNames.PlaybackPlayAllInPanelShuffled, CommandGroup.Playback),
        C(CommandNames.GeneralToggleShuffle, CommandGroup.Player, F.Global | F.Toggle),
        C(CommandNames.GeneralToggleRepeatMode, CommandGroup.Player, F.Global | F.Toggle),
        C("PlaybackToggleReplayGain", CommandGroup.Playback, F.Global | F.Toggle),
        C("PlaybackReplayGainAlbum", CommandGroup.Playback, F.Global),
        C("PlaybackReplayGainSmart", CommandGroup.Playback, F.Global),
        C("PlaybackReplayGainTrack", CommandGroup.Playback, F.Global),
        C("PlaybackVolumeMute", CommandGroup.Player, F.Global),
        C("PlaybackVolumeDown", CommandGroup.Player, F.Global),
        C("PlaybackVolumeUp", CommandGroup.Player, F.Global),
        C("PlaybackTempoDecrease", CommandGroup.Player, F.Global),
        C("PlaybackTempoIncrease", CommandGroup.Player, F.Global),
        C("PlaybackTempoReset", CommandGroup.Player, F.Global),
        C("PlaybackTempoAssignPreset", CommandGroup.Player, F.Global),
        C("PlaybackTempoUsePreset", CommandGroup.Player, F.Global),
        C(CommandNames.GeneralToggleEqualiser, CommandGroup.Player, F.Global | F.Toggle),
        C("GeneralToggleDsp", CommandGroup.Player, F.Global | F.Toggle),
        C("RatingSelectedFilesTickDown", CommandGroup.Rating),
        C("RatingSelectedFilesTickUp", CommandGroup.Rating),
        C("RatingSelectedFilesNone", CommandGroup.Rating),
        C("RatingSelectedFilesToggleLove", CommandGroup.Rating),
        C("RatingNowPlayingTickDown", CommandGroup.Rating, F.Global),
        C("RatingNowPlayingTickUp", CommandGroup.Rating, F.Global),
        C("RatingNowPlayingNone", CommandGroup.Rating, F.Global),
        C("RatingNowPlayingToggleLove", CommandGroup.Rating, F.Global),
        C("SendToAsxFile", CommandGroup.SendTo, F.Internal),
        C("SendToAutoDj", CommandGroup.SendTo),
        C("SendToClipboard", CommandGroup.SendTo),
        C("SendToClipboardNowPlaying", CommandGroup.SendTo),
        C("SendToExternalService", CommandGroup.SendTo),
        .. Numbered(7, i => C($"SendToExternalService{i + 2}", CommandGroup.SendTo)),
        C("SendToExternalServiceNowPlaying", CommandGroup.SendTo),
        C("SendToLibrary", CommandGroup.SendTo),
        C("SendToInbox", CommandGroup.SendTo),
        C("SendToOrganisedFolder", CommandGroup.SendTo),
        C("SendToOrganisedFolderCopy", CommandGroup.SendTo),
        C("SendToActiveDevice", CommandGroup.SendTo),
        C("SendToActivePlaylist", CommandGroup.SendTo),
        C("SendPlayingToActivePlaylist", CommandGroup.SendTo),
        C("SendToAudioBooks", CommandGroup.SendTo, F.Internal),
        C("SendToPodcasts", CommandGroup.SendTo, F.Internal),
        C("SendToVideo", CommandGroup.SendTo, F.Internal),
        C("SendToNewPlaylist", CommandGroup.SendTo),
        C("SendToExternalAudioEditor", CommandGroup.SendTo, F.Internal),
        C("SendToFolderMove", CommandGroup.SendTo),
        C("SendToFolderCopy", CommandGroup.SendTo, F.Internal),
        C("SendToReplaceFileSelectSource", CommandGroup.SendTo),
        C("SendToReplaceFileSelectTarget", CommandGroup.SendTo),
        C("SendToPlaylistAdd", CommandGroup.SendTo, F.Internal),
        C("SendToPlaylistRemove", CommandGroup.SendTo, F.Internal),
        C("FileNewTab", CommandGroup.Tabs),
        C("FileCloseTab", CommandGroup.Tabs),
        C("FileNewPlaylistInTab", CommandGroup.Tabs),
        C("ToolsTagSearchAndReplace", CommandGroup.Tools),
        C("ToolsFindArtwork", CommandGroup.Tools),
        C("ToolsAlbumArtworkManager", CommandGroup.Tools),
        C("ToolsArtistThumbManager", CommandGroup.Tools),
        C("ToolsAutoNumber", CommandGroup.Tools),
        C("ToolsAutoOrganise", CommandGroup.Tools),
        C("ToolsAutoTagAlbum", CommandGroup.Tools),
        C("ToolsAutoTagAll", CommandGroup.Tools),
        C("ToolsAutoTagMissingTags", CommandGroup.Tools),
        C("ToolsAutoTagMissingPictures", CommandGroup.Tools),
        C("ToolsAutoTagInfer", CommandGroup.Tools),
        C("ToolsConvertFormat", CommandGroup.Tools),
        C("ToolsLocateMissingFiles", CommandGroup.Tools),
        C("ToolsAnalyseVolume", CommandGroup.Tools),
        C("ToolsUndoLevelVolume", CommandGroup.Tools),
        C("ToolsRipCd", CommandGroup.Tools),
        C("ToolsSyncPlayCountLastFm", CommandGroup.Tools),
        C("WebDownloadNow", CommandGroup.Web),
        .. Numbered(15, i => C($"WebOpenLink{i}SelectedFile", CommandGroup.Web)),
        C("ViewApplicationMinimise", CommandGroup.View, F.Global),
        C("GeneralShowMainPanel", CommandGroup.View, F.Global),
        C("ViewLayoutArtwork", CommandGroup.View),
        C("ViewLayoutArtists", CommandGroup.View),
        C("ViewLayoutAlbumAndTracks", CommandGroup.View),
        C("ViewLayoutJukebox", CommandGroup.View),
        C("ViewLayoutTrackDetails", CommandGroup.View),
        C(CommandNames.ViewEqualiser, CommandGroup.View, F.Global),
        C("ViewResetTrackBrowser", CommandGroup.View),
        C("ViewResetThumbBrowser", CommandGroup.View),
        C("ViewLyricsFloating", CommandGroup.View, F.Global),
        C("ViewNowPlayingNotification", CommandGroup.View, F.Global),
        C("ViewNowPlayingTrackFinder", CommandGroup.View, F.Global),
        C("ViewToggleShowHeaderBar", CommandGroup.View),
        C("ViewToggleLockDown", CommandGroup.View),
        C("ViewToggleLeftPanel", CommandGroup.View),
        C("ViewToggleLeftMainPanel", CommandGroup.View),
        C("ViewToggleRightMainPanel", CommandGroup.View),
        C("ViewToggleRightPanel", CommandGroup.View),
        C(CommandNames.ViewToggleShowUpcomingTracks, CommandGroup.View, F.Toggle),
        C("ViewToggleVisualiser", CommandGroup.View, F.Global),
        C("ViewVisualiserToggleFullScreen", CommandGroup.View, F.Global),
        C("ViewFilesToEdit", CommandGroup.View),
        C("ViewToggleMiniPlayer", CommandGroup.View, F.Global),
        C("ViewToggleMicroPlayer", CommandGroup.View, F.Global),
        C("ViewJumpList", CommandGroup.View, F.Global),
        C("ViewDecreaseLyricsFont", CommandGroup.View),
        C("ViewIncreaseLyricsFont", CommandGroup.View),
        C("ViewShowFullSizeArtwork", CommandGroup.View),
        C("ViewPauseArtworkRotation", CommandGroup.View),
        C("ViewToggleNowPlayingBar", CommandGroup.View),
        C("SetMainPanelLayout", CommandGroup.View, F.Internal),
        C("GeneralSetFilter", CommandGroup.General, F.Internal),
        C("GeneralToggleScrobbling", CommandGroup.Player, F.Internal | F.Global),
        C("RatingNowPlayingToggleBan", CommandGroup.Rating, F.Internal | F.Global),
        C("RatingSelectedFilesToggleBan", CommandGroup.Rating, F.Internal),
        C("GeneralLocateFileInPlaylist", CommandGroup.General, F.Internal),
        C("GeneralFindSimilarArtist", CommandGroup.General, F.Internal),
        C("GeneralLocateInComputerNowPlayingTrack", CommandGroup.General, F.Internal),
        C("LibraryCreateRadioLink", CommandGroup.File, F.Internal),
        C("LibraryCreatePodcastSubscription", CommandGroup.File, F.Internal),
        C("WebSearchPodcasts", CommandGroup.Web, F.Internal),
        C("ViewApplicationActivate", CommandGroup.View, F.Internal | F.Global),
        C("DeviceSafelyRemove", CommandGroup.File, F.Internal),
        C("ViewSkinsSelect", CommandGroup.View, F.Internal),
        C("ViewSkinsToggleBorder", CommandGroup.View, F.Internal),
        C("FileCreateLibrary", CommandGroup.File, F.Internal),
        C("FileNewPlaylistFolder", CommandGroup.File, F.Internal),
        C("FileNewPlaylist", CommandGroup.File, F.Internal),
        C("FileNewAutoPlaylist", CommandGroup.File, F.Internal),
        C("FileNewRadioPlaylist", CommandGroup.File, F.Internal),
        C("FileNewMusicFolder", CommandGroup.File, F.Internal),
        C("EditPlaylist", CommandGroup.Edit, F.Internal),
        C("PlaylistExport", CommandGroup.File, F.Internal),
        C("DeviceSynchronise", CommandGroup.File, F.Internal),
        C("DeviceCopyPlaylist", CommandGroup.File, F.Internal),
        C("GeneralShowTrackInfo", CommandGroup.General, F.Internal | F.Global),
        C("GeneralSelectVolume", CommandGroup.General, F.Internal | F.Global),
        C("GeneralShowMiniPlayer", CommandGroup.General, F.Internal | F.Global),
        C("PlaylistSave", CommandGroup.File, F.Internal),
        C("PlaylistClear", CommandGroup.File, F.Internal),
        C("PlaylistShuffle", CommandGroup.File, F.Internal),
        C("PlaylistRestoreOrder", CommandGroup.File, F.Internal),
        C("PlaylistUpdateOrder", CommandGroup.File, F.Internal),
        C("ToolsRemoveDuplicates", CommandGroup.Tools, F.Internal),
        C("ToolsRemoveDeadLinks", CommandGroup.Tools, F.Internal),
        C("ToolsManageDuplicates", CommandGroup.Tools),
        C("ToolsBurnCd", CommandGroup.Tools, F.Internal),
        C("ToolsTagCapitalise", CommandGroup.Tools, F.Internal),
        C("ToolsTagResetPlayCount", CommandGroup.Tools, F.Internal),
        C("ToolsTagResetSkipCount", CommandGroup.Tools, F.Internal),
        C("ToolsSyncLastFmLovedTracks", CommandGroup.Tools, F.Internal),
        C("ToolsAutoTagMissingLyrics", CommandGroup.Tools),
        C("DeviceCopySelectedFiles", CommandGroup.File, F.Internal),
        C("EditPasteArtistPicture", CommandGroup.Edit, F.Internal),
        C("EditPasteAlbumPicture", CommandGroup.Edit, F.Internal),
        C("EditRemoveTags", CommandGroup.Tools),
        C("PlaybackVolumeGoto", CommandGroup.Player, F.Internal | F.Global),
        C("ViewToggleVerticalTagEditor", CommandGroup.View),
        C("ViewToggleAzBar", CommandGroup.View),
        C("ViewCollapseNodes", CommandGroup.View),
        .. Numbered(9, i => C($"GeneralGotoTab{i + 1}", CommandGroup.General)),
        C("ViewToolbarSeparator", CommandGroup.View, F.Internal),
        C("ViewShowFilter", CommandGroup.View, F.Internal),
    ];

    private static readonly Dictionary<string, CommandInfo> ByName = All.ToDictionary(c => c.Name, StringComparer.Ordinal);

    /// <summary>The <b>Command</b> with this name, or null for a name Kitara does not know.</summary>
    public static CommandInfo? Find(string name) => ByName.GetValueOrDefault(name);
}
