using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Kitara.App.Theme;
using Kitara.Audio;
using Kitara.Library;
using Kitara.Platform;
using Kitara.Playback;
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

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        // Kitara Light is the only theme in milestone 01; its tokens live in the Light dictionary.
        Resources.ThemeDictionaries[ThemeVariant.Light] = KitaraLight.CreateDictionary();
    }

    /// <summary>
    /// The composition root: hand-written, no container. It builds Audio (shared output on the
    /// default device), Playback, the <b>Library</b> in the default folder (created on first start)
    /// and the view models, and disposes them in reverse order at exit.
    /// </summary>
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            LoadFFmpeg(LoggerFactory.CreateLogger<App>());
            var output = new DeviceAudioOutput();
            var engine = new AudioEngine(output, LoggerFactory.CreateLogger<AudioEngine>());
            var player = new Player(engine, LoggerFactory.CreateLogger<Player>());
            // Ticket 04 of milestone 02 adds the lock ("Kitara is already running") and the message
            // for a Library that cannot be opened.
            var library = SqliteLibrary.Open(LibraryFolderToOpen(), new TagReader(), LoggerFactory.CreateLogger<SqliteLibrary>());
            var viewModel = new MainWindowViewModel(player, library);
            desktop.MainWindow = new MainWindow { DataContext = viewModel };
            desktop.Exit += (_, _) =>
            {
                viewModel.Dispose();
                library.Dispose();
                player.Dispose();
                engine.Dispose();
                output.Dispose();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// The default <b>Library</b> folder, or the folder named by <see cref="LibraryFolderVariableName"/>
    /// when it holds a full path: how developers and the owner's performance runs open a Library made
    /// by the developer tool (tools/Kitara.LibraryGen) without touching their own.
    /// </summary>
    private static string LibraryFolderToOpen() =>
        Environment.GetEnvironmentVariable(LibraryFolderVariableName) is { Length: > 0 } folder && Path.IsPathFullyQualified(folder)
            ? folder
            : LibraryFolder.ForCurrentOs();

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

    [LoggerMessage(Level = LogLevel.Error, Message = "Kitara's FFmpeg could not be loaded; files will not play")]
    private static partial void LogFFmpegFailed(ILogger logger, Exception exception);
}
