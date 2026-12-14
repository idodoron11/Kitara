using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Kitara.App.Frame;
using Kitara.App.Localisation;
using Kitara.App.Logging;
using Kitara.Platform;
using Microsoft.Extensions.Logging;

namespace Kitara.App;

internal static partial class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        using KitaraLogging logging = KitaraLogging.Start(
            LogFolder.ForCurrentOs(),
            Environment.GetEnvironmentVariable(KitaraLogging.LevelVariableName));
        logging.HookUnhandledExceptions();

        ILogger logger = logging.LoggerFactory.CreateLogger(typeof(Program));
        LogStarting(
            logger,
            typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown",
            RuntimeInformation.OSDescription,
            RuntimeInformation.ProcessArchitecture,
            logging.MinimumLevel);

        // Developers only: the pseudo-locale, to check that longer translations fit.
        if (PseudoLocale.FromSwitch(Environment.GetEnvironmentVariable(PseudoLocale.SwitchVariableName)) is { } pseudo)
        {
            CultureInfo.DefaultThreadCurrentUICulture = pseudo;
            CultureInfo.CurrentUICulture = pseudo;
        }

        int exitCode = BuildAvaloniaApp(logging.LoggerFactory).StartWithClassicDesktopLifetime(args);
        LogExited(logger, exitCode);
        return exitCode;
    }

    // Used by the Avalonia previewer, which runs without Kitara's logging.
    public static AppBuilder BuildAvaloniaApp() => BuildAvaloniaApp(null);

    private static AppBuilder BuildAvaloniaApp(ILoggerFactory? loggerFactory)
    {
        if (Host.Os == HostOs.Linux)
        {
            // The window manager's decorations only: the experimental X11 drawn decorations stay off.
            foreach (var variable in KitaraPlatformOptions.X11DrawnDecorationVariables) Environment.SetEnvironmentVariable(variable, null);
        }

        // No font is set: text uses each OS's UI font, so Kitara reads like the OS around it.
        return AppBuilder.Configure(() => loggerFactory is null ? new App() : new App { LoggerFactory = loggerFactory })
            .UsePlatformDetect()
            .With(KitaraPlatformOptions.X11)
            .LogToTrace();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Kitara {Version} starting on {Os} ({Architecture}); log level {Level}")]
    private static partial void LogStarting(ILogger logger, string version, string os, Architecture architecture, LogLevel level);

    [LoggerMessage(Level = LogLevel.Information, Message = "Kitara exited with code {ExitCode}")]
    private static partial void LogExited(ILogger logger, int exitCode);
}
