using Kitara.App.Commands;

namespace Kitara.App.Tests.Commands;

/// <summary>
/// The <b>Command</b> catalogue against the reference build's command table.
/// </summary>
/// <remarks>
/// <c>commands.tsv</c> beside this file is the reference build's command enumeration, one value
/// per row, columns <c>value name value_3_6</c>. <c>None</c> and the two Send-To range markers are
/// not commands a user can run.
/// </remarks>
public sealed class CommandCatalogueTests
{
    private static readonly string[] NotCommands = ["None", "SendToCommandsStart", "SendToCommandsEnd"];

    private static IReadOnlyList<string> TableNames() =>
        [.. File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Commands", "commands.tsv"))
            .Skip(1)
            .Select(line => line.Split('\t')[1])];

    [Fact]
    public void The_catalogue_lists_every_command_in_the_table_in_its_order_and_nothing_else()
    {
        var expected = TableNames().Except(NotCommands).ToArray();

        Assert.Equal(274, expected.Length);
        Assert.Equal(expected, CommandCatalogue.All.Select(c => c.Name));
    }

    [Fact]
    public void Every_command_has_an_English_label_that_starts_with_its_hotkey_list_prefix_and_a_group()
    {
        Assert.All(CommandCatalogue.All, command =>
        {
            Assert.False(string.IsNullOrWhiteSpace(command.Label), command.Name);
            Assert.True(Enum.IsDefined(command.Group), command.Name);
            Assert.Contains(": ", command.Label);
        });
        Assert.Equal(CommandCatalogue.All.Count, CommandCatalogue.All.Select(c => c.Label).Distinct().Count());
    }

    [Theory]
    [InlineData("PlaybackPlayPause", "Playback: Play/Pause", CommandGroup.Playback)]
    [InlineData("PlaybackStop", "Playback: Stop", CommandGroup.Playback)]
    [InlineData("FileScanNewMedia", "File: Scan Folders for New Files", CommandGroup.File)]
    [InlineData("FileOpenUrl", "File: Open File or Stream", CommandGroup.File)]
    [InlineData("EditSelectAll", "Edit: Select All", CommandGroup.Edit)]
    [InlineData("GeneralToggleShuffle", "Player: Toggle Shuffle", CommandGroup.Player)]
    [InlineData("FileNewTab", "Tabs: New Tab", CommandGroup.Tabs)]
    [InlineData("NowPlayingListClear", "Now Playing List: Clear", CommandGroup.NowPlayingList)]
    [InlineData("RatingSelectedFiles45", "Rate Selected Tracks: 4.5 Stars", CommandGroup.Rating)]
    [InlineData("SendToInbox", "Send To: Inbox", CommandGroup.SendTo)]
    [InlineData("MultiMediaPlayPause", "Multimedia: Play/Pause", CommandGroup.Multimedia)]
    [InlineData("WebOpenLink0SelectedFile", "Web: Open Link 1 (Selected Files)", CommandGroup.Web)]
    [InlineData("ViewToggleAzBar", "View: Toggle Show AZ Bar", CommandGroup.View)]
    [InlineData("GeneralExitApplication", "General: Exit Kitara", CommandGroup.General)]
    public void Labels_and_groups_follow_the_hotkey_list(string name, string label, CommandGroup group)
    {
        var command = CommandCatalogue.Find(name)!;

        Assert.Equal(label, command.Label);
        Assert.Equal(group, command.Group);
    }

    [Fact]
    public void Commands_without_an_action_label_cannot_take_a_hotkey_and_every_other_can()
    {
        string[] internalCommands =
        [
            "EditReopen", "EditCut", "GeneralRefreshSmartPlaylist", "SendToAsxFile", "SendToAudioBooks",
            "SendToPodcasts", "SendToVideo", "SendToExternalAudioEditor", "SendToFolderCopy", "SendToPlaylistAdd",
            "SendToPlaylistRemove", "SetMainPanelLayout", "GeneralSetFilter", "GeneralToggleScrobbling",
            "RatingNowPlayingToggleBan", "RatingSelectedFilesToggleBan", "GeneralLocateFileInPlaylist",
            "GeneralFindSimilarArtist", "GeneralLocateInComputerNowPlayingTrack", "LibraryCreateRadioLink",
            "LibraryCreatePodcastSubscription", "WebSearchPodcasts", "ViewApplicationActivate", "DeviceSafelyRemove",
            "ViewSkinsSelect", "ViewSkinsToggleBorder",
            // FileCreateLibrary to PlaylistUpdateOrder, in table order.
            "FileCreateLibrary", "FileNewPlaylistFolder", "FileNewPlaylist", "FileNewAutoPlaylist", "FileNewRadioPlaylist",
            "FileNewMusicFolder", "EditPlaylist", "PlaylistExport", "DeviceSynchronise", "DeviceCopyPlaylist",
            "GeneralShowTrackInfo", "GeneralSelectVolume", "GeneralShowMiniPlayer", "PlaylistSave", "PlaylistClear",
            "PlaylistShuffle", "PlaylistRestoreOrder", "PlaylistUpdateOrder",
            "DeviceCopySelectedFiles", "ToolsRemoveDuplicates", "ToolsRemoveDeadLinks", "ToolsBurnCd", "ToolsTagCapitalise",
            "ToolsTagResetPlayCount", "ToolsTagResetSkipCount", "ToolsSyncLastFmLovedTracks", "EditPasteArtistPicture",
            "EditPasteAlbumPicture", "PlaybackVolumeGoto", "ViewToolbarSeparator", "ViewShowFilter",
        ];

        Assert.Equal(internalCommands.Order(StringComparer.Ordinal),
            CommandCatalogue.All.Where(c => !c.IsAssignable).Select(c => c.Name).Order(StringComparer.Ordinal));
        Assert.True(CommandCatalogue.Find("SendToExternalService8")!.IsAssignable);
        Assert.True(CommandCatalogue.Find("WebOpenLink14SelectedFile")!.IsAssignable);
        Assert.True(CommandCatalogue.Find("ToolsManageDuplicates")!.IsAssignable);
    }

    [Fact]
    public void Exactly_the_seven_toggle_commands_are_marked_as_toggles()
    {
        Assert.Equal(
            ["GeneralToggleDsp", "GeneralToggleEqualiser", "GeneralToggleRepeatMode", "GeneralToggleShuffle", "PlaybackStopAfterCurrent", "PlaybackToggleReplayGain", "ViewToggleShowUpcomingTracks"],
            CommandCatalogue.All.Where(c => c.IsToggle).Select(c => c.Name).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("MultiMediaPlayPause", true)]
    [InlineData("PlaybackPlayPause", true)]
    [InlineData("PlaybackSkipForward", true)]
    [InlineData("RatingNowPlaying5", true)]
    [InlineData("ViewJumpList", true)]
    [InlineData("GeneralExitApplication", true)]
    [InlineData("RatingSelectedFiles5", false)]
    [InlineData("EditSelectAll", false)]
    [InlineData("FileScanNewMedia", false)]
    [InlineData("ViewToggleShowHeaderBar", false)]
    [InlineData("GeneralRestart", false)]
    public void The_commands_that_make_sense_globally_may_be_global(string name, bool mayBeGlobal) =>
        Assert.Equal(mayBeGlobal, CommandCatalogue.Find(name)!.MayBeGlobal);

    [Fact]
    public void An_unknown_name_finds_nothing() => Assert.Null(CommandCatalogue.Find("NoSuchCommand"));
}
