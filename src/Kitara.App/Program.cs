using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Kitara.App.Frame;
using Kitara.App.Logging;
using Kitara.Platform;
using Microsoft.Extensions.Logging;

namespace Kitara.App;

internal static partial class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // Read once: portable mode's marker decides every folder, the logs' first.
        KitaraFolders folders = KitaraFolders.ForCurrentOs();
        using KitaraLogging logging = KitaraLogging.Start(
            folders.Logs,
            Environment.GetEnvironmentVariable(KitaraLogging.LevelVariableName));
        logging.HookUnhandledExceptions();

        ILogger logger = logging.LoggerFactory.CreateLogger(typeof(Program));
        LogStarting(
            logger,
            typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown",
            RuntimeInformation.OSDescription,
            RuntimeInformation.ProcessArchitecture,
            logging.MinimumLevel);
        if (folders.IsPortable) LogPortable(logger, Path.GetDirectoryName(folders.Settings)!);

        int exitCode = BuildAvaloniaApp(logging.LoggerFactory, folders).StartWithClassicDesktopLifetime(args);
        LogExited(logger, exitCode);
        return exitCode;
    }

    // Used by the Avalonia previewer, which runs without Kitara's logging.
    public static AppBuilder BuildAvaloniaApp() => BuildAvaloniaApp(null, KitaraFolders.ForCurrentOs());

    private static AppBuilder BuildAvaloniaApp(ILoggerFactory? loggerFactory, KitaraFolders folders)
    {
        if (Host.Os == HostOs.Linux)
        {
            // The window manager's decorations only: the experimental X11 drawn decorations stay off.
            foreach (var variable in KitaraPlatformOptions.X11DrawnDecorationVariables) Environment.SetEnvironmentVariable(variable, null);
        }

        // No font is set: text uses each OS's UI font, so Kitara reads like the OS around it.
        return AppBuilder.Configure(() => loggerFactory is null ? new App { Folders = folders } : new App { LoggerFactory = loggerFactory, Folders = folders })
            .UsePlatformDetect()
            .With(KitaraPlatformOptions.X11)
            .LogToTrace();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Kitara {Version} starting on {Os} ({Architecture}); log level {Level}")]
    private static partial void LogStarting(ILogger logger, string version, string os, Architecture architecture, LogLevel level);

    [LoggerMessage(Level = LogLevel.Information, Message = "Portable mode: Kitara keeps its data in {DataFolder}")]
    private static partial void LogPortable(ILogger logger, string dataFolder);

    [LoggerMessage(Level = LogLevel.Information, Message = "Kitara exited with code {ExitCode}")]
    private static partial void LogExited(ILogger logger, int exitCode);
}
