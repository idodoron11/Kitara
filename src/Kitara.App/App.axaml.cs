using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Kitara.App.Commands;
using Kitara.App.Features.Preferences;
using Kitara.App.Features.Startup;
using Kitara.App.Frame;
using Kitara.App.Localisation;
using Kitara.App.Theme;
using Kitara.Audio;
using Kitara.Library;
using Kitara.Platform;
using Kitara.Playback;
using Kitara.Settings;
using Kitara.Tags;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App;

public sealed partial class App : Application
{
    /// <summary>The environment variable that opens another <b>Library</b> folder than the default.</summary>
    public const string LibraryFolderVariableName = "KITARA_LIBRARY_FOLDER";

    /// <summary>Where the composition root gets loggers for the modules it constructs.</summary>
    public ILoggerFactory LoggerFactory { get; init; } = NullLoggerFactory.Instance;

    /// <summary>Where the settings and the default <b>Library</b> are kept: installed, or beside Kitara in portable mode.</summary>
    public KitaraFolders Folders { get; init; } = KitaraFolders.ForCurrentOs();

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        // Each Theme's tokens live in its variant's dictionary; the windows' content scopes pick one.
        Resources.ThemeDictionaries[ThemeVariant.Light] = KitaraLight.CreateDictionary();
        Resources.ThemeDictionaries[ThemeVariant.Dark] = KitaraDark.CreateDictionary();
        ActiveTheme.Show(Resources, BuiltInTheme.KitaraLight); // until the settings are read
        BaseFont.Show(Resources, FontSettings.Family.Default, FontSettings.Size.Default); // likewise
    }

    /// <summary>
    /// The composition root: hand-written, no container. It opens the settings, which it saves at exit
    /// once every window has closed, and shows Kitara in the language they hold. It builds Audio (shared output on the default device), Playback,
    /// the <b>Library</b> in the default folder (created on first start), Now Playing and the view models, and
    /// disposes them in reverse order at exit. When the Library cannot be
    /// opened (another Kitara holds it, or it is unreadable) it shows only the reason and exits.
    /// </summary>
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var logger = LoggerFactory.CreateLogger<App>();
            LoadFFmpeg(logger);
            var settings = SettingsStore.Open(Folders.Settings, LoggerFactory.CreateLogger<SettingsStore>());
            desktop.Exit += (_, _) => settings.Dispose(); // after every window has closed and stored its UI state
            // Before any window reads a string; a language change takes effect at the next start.
            var languages = Languages.ForThisProcess();
            CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentUICulture = languages.UiCultureFor(settings);
            // Before any window shows, so the first frame is already in the chosen Theme.
            var theme = new ActiveTheme(Resources, settings, new PlatformSystemTheme(PlatformSettings));
            desktop.Exit += (_, _) => theme.Dispose();
            var font = new BaseFont(Resources, settings);
            desktop.Exit += (_, _) => font.Dispose();
            SqliteLibrary library;
            try
            {
                // The Library's lock keeps a second Kitara out; it only says so and exits. Passing
                // its files to the running Kitara is milestone 15's.
                library = SqliteLibrary.Open(LibraryFolderToOpen(), new TagReader(), LoggerFactory.CreateLogger<SqliteLibrary>(), probe: new FFmpegAudioProbe());
            }
            catch (LibraryOpenException ex)
            {
                LogLibraryNotOpened(logger, ex.Failure, ex);
                desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown; // the window's exit request sets the exit code
                desktop.MainWindow = StartupFailure.CreateWindow(ex, desktop.Shutdown);
                base.OnFrameworkInitializationCompleted();
                return;
            }

            var output = new DeviceAudioOutput();
            var engine = new AudioEngine(output, LoggerFactory.CreateLogger<AudioEngine>());
            var player = new Player(engine, LoggerFactory.CreateLogger<Player>());
            var nowPlaying = new NowPlaying(player, library, LoggerFactory.CreateLogger<NowPlaying>());
            var viewModel = new MainWindowViewModel(nowPlaying, library);
            viewModel.Message.ShowSettingsRecoveries(settings.Recoveries);
            var exit = new DesktopApplicationExit(desktop);
            MainWindow mainWindow = null!;
            mainWindow = new MainWindow
            {
                DataContext = viewModel,
                ScrollWake = new PlatformScrollWake(Platform.ScrollWake.ForCurrentOs()),
                ApplicationExit = exit,
                Settings = settings,
                // The sections are made when the dialog opens, after the window exists.
                Preferences = new PreferencesDialog(new PreferencesContext(settings, exit), () =>
                [
                    new LanguageSection(languages), new ThemeModeSection(), new FontSection(),
                    new HotkeysSection(mainWindow.Commands, mainWindow.HostOs),
                ]),
            };
            WindowPlacement.Attach(mainWindow, settings, RememberedPlacement.MainWindow);
            // macOS: Kitara's items in the application menu (macOS adds Hide and Quit); setting it
            // also keeps Avalonia's own About item out.
            if (Host.Os == HostOs.MacOS) NativeMenu.SetMenu(this, MacApplicationMenu.Build(mainWindow.Commands));
            desktop.MainWindow = mainWindow;
            desktop.Exit += (_, _) =>
            {
                viewModel.Dispose();
                nowPlaying.Dispose(); // before the Library and the player it uses
                library.Dispose();
                player.Dispose();
                engine.Dispose();
                output.Dispose();
                exit.StartAgainIfRestarting(); // last: the new Kitara needs the Library free
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// The default <b>Library</b> folder, or the folder named by <see cref="LibraryFolderVariableName"/>
    /// when it holds a full path: how developers and the owner's performance runs open a Library made
    /// by the developer tool (tools/Kitara.LibraryGen) without touching their own.
    /// </summary>
    private string LibraryFolderToOpen() =>
        Environment.GetEnvironmentVariable(LibraryFolderVariableName) is { Length: > 0 } folder && Path.IsPathFullyQualified(folder)
            ? folder
            : Folders.Library;

    /// <summary>
    /// Loads Kitara's FFmpeg up front and logs what it offers, so a missing or broken FFmpeg shows
    /// in the log at start (CI's smoke launch of the Native AOT build checks this line).
    /// </summary>
    private static void LoadFFmpeg(ILogger logger)
    {
        try
        {
            var info = KitaraFFmpeg.Describe();
            LogFFmpegLoaded(logger, info.Version, info.AudioDecoders.Count, info.HasSoxr);
        }
        catch (Exception ex)
        {
            LogFFmpegFailed(logger, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Kitara FFmpeg {Version} loaded: {Decoders} audio decoders, soxr {HasSoxr}")]
    private static partial void LogFFmpegLoaded(ILogger logger, string version, int decoders, bool hasSoxr);

    [LoggerMessage(Level = LogLevel.Error, Message = "The library could not be opened ({Failure}); Kitara exits")]
    private static partial void LogLibraryNotOpened(ILogger logger, LibraryOpenFailure failure, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Kitara's FFmpeg could not be loaded; files will not play")]
    private static partial void LogFFmpegFailed(ILogger logger, Exception exception);
}
