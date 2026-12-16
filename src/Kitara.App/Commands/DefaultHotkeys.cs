using Avalonia.Input;
using Kitara.Platform;

namespace Kitara.App.Commands;

/// <summary>
/// The <b>Default</b> <b>Hotkeys</b> per OS: the reference build's default set on Windows and Linux; on
/// macOS the same with Ctrl as Cmd (Alt is the Option key either way), leaving out any key macOS
/// reserves for itself (Cmd+Q quit, Cmd+H hide, Cmd+Comma settings, Cmd+W close window).
/// </summary>
public static class DefaultHotkeys
{
    private static readonly (string Key, string Command, bool Global)[] Table =
    [
        ("F2", "EditClickedColumn", false),
        ("F5", "GeneralReload", false),
        ("Ctrl+T", "FileNewTab", false),
        ("Ctrl+W", "FileCloseTab", false),
        ("Insert", "FileScanNewMedia", false),
        ("Ctrl+A", "EditSelectAll", false),
        ("Ctrl+X", "EditCut", false),
        ("Ctrl+C", "EditCopy", false),
        ("Ctrl+V", "EditPaste", false),
        ("Shift+Enter", "EditProperties", false),
        ("Ctrl+F", "EditCustomSearch", false),
        ("Ctrl+O", "EditPreferences", false),
        ("Alt+NumPadMinus", "RatingSelectedFilesTickDown", false),
        ("Alt+NumPadPlus", "RatingSelectedFilesTickUp", false),
        ("Alt+0", "RatingSelectedFiles0", false),
        ("Alt+1", "RatingSelectedFiles1", false),
        ("Alt+2", "RatingSelectedFiles2", false),
        ("Alt+3", "RatingSelectedFiles3", false),
        ("Alt+4", "RatingSelectedFiles4", false),
        ("Alt+5", "RatingSelectedFiles5", false),
        ("Alt+Minus", "RatingSelectedFilesNone", false),
        ("Ctrl+Alt+NumPadMinus", "RatingNowPlayingTickDown", false),
        ("Ctrl+Alt+NumPadPlus", "RatingNowPlayingTickUp", false),
        ("Ctrl+Alt+0", "RatingNowPlaying0", false),
        ("Ctrl+Alt+1", "RatingNowPlaying1", false),
        ("Ctrl+Alt+2", "RatingNowPlaying2", false),
        ("Ctrl+Alt+3", "RatingNowPlaying3", false),
        ("Ctrl+Alt+4", "RatingNowPlaying4", false),
        ("Ctrl+Alt+5", "RatingNowPlaying5", false),
        ("Ctrl+Alt+Minus", "RatingNowPlayingNone", false),
        ("Ctrl+D", "NowPlayingBookmark", false),
        ("MediaNextTrack", "MultiMediaNext", true),
        ("MediaPlayPause", "MultiMediaPlayPause", true),
        ("MediaPreviousTrack", "MultiMediaPrevious", true),
        ("MediaStop", "MultiMediaStop", true),
        ("Alt+Enter", "PlaybackPlayNow", false),
        ("Ctrl+N", "PlaybackNextTrack", false),
        ("Ctrl+Alt+V", "PlaybackVolumeMute", false),
        ("Ctrl+Alt+Up", "PlaybackVolumeUp", false),
        ("Ctrl+Alt+Down", "PlaybackVolumeDown", false),
        ("Ctrl+Enter", "PlaybackPlayLast", false),
        ("Ctrl+Shift+Enter", "PlaybackPlayNext", false),
        ("Ctrl+P", "PlaybackPlayPause", false),
        ("Ctrl+B", "PlaybackPreviousTrack", false),
        ("Ctrl+S", "PlaybackStop", false),
        ("Ctrl+R", "ToolsAutoOrganise", false),
        ("Alt+R", "ToolsRipCd", false),
        ("Ctrl+Shift+T", "ToolsAutoTagAlbum", false),
        ("Ctrl+L", "ToolsAutoTagAll", false),
        ("Ctrl+Shift+V", "ToolsAnalyseVolume", false),
        ("Alt+J", "ViewJumpList", true),
        ("Alt+E", "ViewFilesToEdit", false),
        ("Alt+F", "ViewNowPlayingTrackFinder", false),
        ("F11", "ViewVisualiserToggleFullScreen", false),
        ("MouseXButton1", "PlaybackPreviousTrack", false),
        ("MouseXButton2", "PlaybackNextTrack", false),
    ];

    private static readonly Hotkey[] MacOSReserved =
    [
        new(Key.Q, KeyModifiers.Meta),
        new(Key.H, KeyModifiers.Meta),
        new(Key.OemComma, KeyModifiers.Meta),
        new(Key.W, KeyModifiers.Meta),
    ];

    private static readonly IReadOnlyList<HotkeyBinding> WindowsAndLinux =
        [.. Table.Select(row => new HotkeyBinding(Hotkey.Parse(row.Key), row.Command, row.Global))];

    private static readonly IReadOnlyList<HotkeyBinding> MacOS =
        [.. WindowsAndLinux.Select(ForMac).Where(binding => !MacOSReserved.Contains(binding.Hotkey))];

    /// <summary>The <b>Default</b> <b>Hotkeys</b> of the given OS, in the reference build's order.</summary>
    public static IReadOnlyList<HotkeyBinding> For(HostOs os) => os == HostOs.MacOS ? MacOS : WindowsAndLinux;

    private static HotkeyBinding ForMac(HotkeyBinding binding)
    {
        var modifiers = binding.Hotkey.Modifiers;
        if (!modifiers.HasFlag(KeyModifiers.Control)) return binding;
        return binding with { Hotkey = binding.Hotkey with { Modifiers = (modifiers & ~KeyModifiers.Control) | KeyModifiers.Meta } };
    }
}
