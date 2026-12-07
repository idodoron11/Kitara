using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;
using NLog.Config;
using NLog.Extensions.Logging;
using NLog.Targets;
using MelLogLevel = Microsoft.Extensions.Logging.LogLevel;
using NLogLevel = NLog.LogLevel;

namespace Kitara.App.Logging;

/// <summary>
/// Kitara's logging: one file per day named <c>kitara-YYYY-MM-DD.log</c> in a folder,
/// files older than <see cref="RetentionDays"/> days removed, level Information unless
/// <c>KITARA_LOG_LEVEL</c> names another <see cref="MelLogLevel"/>. Modules log through
/// <see cref="ILogger{T}"/> from <see cref="LoggerFactory"/>; NLog does the writing,
/// configured here in code only (no config file, no extension loading).
/// </summary>
public sealed partial class KitaraLogging : IDisposable
{
    /// <summary>The environment variable that sets the log level.</summary>
    public const string LevelVariableName = "KITARA_LOG_LEVEL";

    /// <summary>Log files dated more than this many days before today are removed.</summary>
    public const int RetentionDays = 14;

    private const string FilePrefix = "kitara-";
    private const string FileSuffix = ".log";
    private const string DateFormat = "yyyy-MM-dd";

    private readonly string _folder;
    private readonly NLog.LogFactory _nlog;
    private readonly ILogger _logger;
    private readonly Timer _retentionTimer;
    private int _disposed;

    private KitaraLogging(string folder, MelLogLevel level, string? unrecognisedLevel)
    {
        _folder = folder;
        MinimumLevel = level;
        Directory.CreateDirectory(folder);
        RemoveExpiredFiles();

        _nlog = CreateNLog(folder, level);
        LoggerFactory = new LoggerFactory(
            [new NLogLoggerProvider(new NLogProviderOptions { ShutdownOnDispose = true }, _nlog)],
            new LoggerFilterOptions { MinLevel = level });
        _logger = LoggerFactory.CreateLogger<KitaraLogging>();

        if (unrecognisedLevel is not null)
        {
            LogUnrecognisedLevel(_logger, LevelVariableName, unrecognisedLevel, level);
        }

        // Kitara can run for weeks; sweep again every few hours, not only at start.
        _retentionTimer = new Timer(_ => RemoveExpiredFiles(), null, TimeSpan.FromHours(6), TimeSpan.FromHours(6));
    }

    /// <summary>Where modules get their loggers.</summary>
    public ILoggerFactory LoggerFactory { get; }

    /// <summary>The lowest level written to the file.</summary>
    public MelLogLevel MinimumLevel { get; }

    /// <summary>
    /// Starts logging to <paramref name="folder"/>. <paramref name="levelVariable"/> is the value of
    /// <c>KITARA_LOG_LEVEL</c> (null when unset): a <see cref="MelLogLevel"/> name, any case.
    /// </summary>
    public static KitaraLogging Start(string folder, string? levelVariable)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        MelLogLevel level = MelLogLevel.Information;
        string? unrecognised = null;
        if (!string.IsNullOrWhiteSpace(levelVariable))
        {
            if (TryParseLevel(levelVariable.Trim(), out MelLogLevel parsed))
            {
                level = parsed;
            }
            else
            {
                unrecognised = levelVariable;
            }
        }

        return new KitaraLogging(folder, level, unrecognised);
    }

    /// <summary>
    /// Logs every unhandled exception on any thread, and unobserved task exceptions.
    /// A terminating exception is flushed to disk before the runtime ends the process.
    /// </summary>
    public void HookUnhandledExceptions()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            LogUnhandledException(e.ExceptionObject as Exception ?? new InvalidOperationException(Convert.ToString(e.ExceptionObject, CultureInfo.InvariantCulture)), e.IsTerminating);
        TaskScheduler.UnobservedTaskException += (_, e) =>
            LogUnhandledException(e.Exception, isTerminating: false);
    }

    /// <summary>Logs <paramref name="exception"/>; when <paramref name="isTerminating"/>, also flushes the file.</summary>
    public void LogUnhandledException(Exception exception, bool isTerminating)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (isTerminating)
        {
            LogTerminatingException(_logger, exception);
            _nlog.Flush(TimeSpan.FromSeconds(5));
        }
        else
        {
            LogUnobservedException(_logger, exception);
        }
    }

    /// <summary>Flushes and closes the log file.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _retentionTimer.Dispose();
        LoggerFactory.Dispose();
        _nlog.Dispose();
    }

    private static bool TryParseLevel(string text, out MelLogLevel level) =>
        // Names only: Enum.TryParse would also accept numbers.
        Enum.TryParse(text, ignoreCase: true, out level) && !char.IsAsciiDigit(text[0]) && text[0] != '-' && Enum.IsDefined(level);

    private static NLog.LogFactory CreateNLog(string folder, MelLogLevel level)
    {
        // Configured in code only. NLog looks for NLog.config only when its Configuration is read
        // before one is set; it is set below, before any logger exists. NLog 6 does not scan for
        // extension assemblies, and NLog.Extensions.Logging reads appsettings only through its
        // IConfiguration/hosting extensions, which Kitara does not call.
        var factory = new NLog.LogFactory();

        var file = new FileTarget("file")
        {
            FileName = Path.Combine(folder, FilePrefix + "${shortdate}" + FileSuffix),
            Layout = "${longdate} ${level:uppercase=true:padding=-5} ${logger:shortName=true}: ${message}${onexception:inner=${newline}${exception:format=tostring}}",
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            KeepFileOpen = true,
            CreateDirs = true,
        };

        var config = new LoggingConfiguration(factory);
        if (level != MelLogLevel.None)
        {
            config.AddRule(ToNLog(level), NLogLevel.Fatal, file);
        }

        factory.Configuration = config;
        return factory;
    }

    private static NLogLevel ToNLog(MelLogLevel level) => level switch
    {
        MelLogLevel.Trace => NLogLevel.Trace,
        MelLogLevel.Debug => NLogLevel.Debug,
        MelLogLevel.Information => NLogLevel.Info,
        MelLogLevel.Warning => NLogLevel.Warn,
        MelLogLevel.Error => NLogLevel.Error,
        _ => NLogLevel.Fatal,
    };

    private void RemoveExpiredFiles()
    {
        DateTime oldestKept = DateTime.Now.Date.AddDays(-RetentionDays);
        try
        {
            foreach (string path in Directory.EnumerateFiles(_folder, FilePrefix + "*" + FileSuffix))
            {
                string name = Path.GetFileName(path);
                string datePart = name[FilePrefix.Length..^FileSuffix.Length];
                if (DateTime.TryParseExact(datePart, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime date)
                    && date < oldestKept)
                {
                    TryDelete(path);
                }
            }
        }
        catch (IOException)
        {
            // The folder vanished or is unreadable; the next sweep tries again.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [LoggerMessage(Level = MelLogLevel.Warning, Message = "{Variable} value '{Value}' is not a log level (Trace, Debug, Information, Warning, Error, Critical, None); using {Level}")]
    private static partial void LogUnrecognisedLevel(ILogger logger, string variable, string value, MelLogLevel level);

    [LoggerMessage(Level = MelLogLevel.Critical, Message = "Unhandled exception; Kitara is exiting")]
    private static partial void LogTerminatingException(ILogger logger, Exception exception);

    [LoggerMessage(Level = MelLogLevel.Error, Message = "Unobserved task exception")]
    private static partial void LogUnobservedException(ILogger logger, Exception exception);
}
