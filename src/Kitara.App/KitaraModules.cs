using Kitara.App.Features.Equaliser;
using Kitara.App.Features.NowPlaying;
using Kitara.App.Features.Startup;
using Kitara.App.Features.Volume;
using Kitara.Audio;
using Kitara.Library;
using Kitara.Playback;
using Kitara.Settings;
using Kitara.Tags;
using Microsoft.Extensions.Logging;

namespace Kitara.App;

/// <summary>
/// The modules under the windows: the <b>Library</b>, Audio, Playback and Now Playing, over the open
/// settings. <see cref="Dispose"/> is Kitara's exit order: each part closes while what it still
/// needs is open. The composition root disposes it once every window has closed.
/// </summary>
public sealed partial class KitaraModules : IDisposable
{
    private static readonly TimeSpan LongestWaitForPresets = TimeSpan.FromSeconds(2);

    /// <summary>
    /// How long a command waits for a disk, several times at most, before it goes on without. Longer than a drive that works needs, so that what it gives is there in time; and
    /// short enough for Kitara to end within 2 s though one hangs: while it closes, Now Playing and the player each wait so long in vain once at most, and the engine for its threads.
    /// </summary>
    private static readonly TimeSpan PatienceWithDisks = TimeSpan.FromMilliseconds(300);

    private readonly ILogger<KitaraModules> _logger;
    private readonly SettingsStore _settings;
    private readonly IAudioOutput _output;
    private readonly AudioEngine _engine;
    private readonly Player _player;
    private readonly NowPlaying _nowPlaying;
    private readonly SqliteLibrary _library;

    private KitaraModules(SettingsStore settings, SqliteLibrary library, EqualiserPresetStore equaliserPresets, IAudioOutput output, ILoggerFactory loggers)
    {
        _logger = loggers.CreateLogger<KitaraModules>();
        _settings = settings;
        _library = library;
        EqualiserPresets = equaliserPresets;
        _output = output;
        _engine = new AudioEngine(output, loggers.CreateLogger<AudioEngine>(), patience: PatienceWithDisks);
        _engine.SetVolume(VolumeSettings.GainIn(settings)); // before Now Playing, which may resume playback at once
        _player = new Player(_engine, loggers.CreateLogger<Player>());
        _player.SetSmoothFades(settings.Get(NowPlayingSettings.SmoothFades)); // before it too
        var (device, isExclusive, fixedRate) = NowPlayingSettings.OutputIn(settings);
        _player.SetOutputDevice(device, isExclusive, fixedRate);
        _player.SetBufferLength(NowPlayingSettings.BufferLengthIn(settings));
        _nowPlaying = new NowPlaying(_player, library, loggers.CreateLogger<NowPlaying>(), startUp: StartAndCloseSettings.StartUpModeOf(settings),
            equaliser: EqualiserSettings.HeardIn(settings, equaliserPresets), patience: PatienceWithDisks);
    }

    /// <summary>For tests, which have its disks hang.</summary>
    internal AudioEngine Engine => _engine;

    public ILibrary Library => _library;

    public INowPlaying NowPlaying => _nowPlaying;

    /// <summary>The <b>Equaliser presets</b>, with the user's own as they were at the start.</summary>
    public EqualiserPresetStore EqualiserPresets { get; }

    /// <summary>
    /// Opens the Library in <paramref name="libraryFolder"/> (created on first start) and builds the
    /// rest over it. Dispose then also closes <paramref name="settings"/> and the output.
    /// </summary>
    /// <param name="equaliserFolder">The folder of the user's own <b>Equaliser presets</b>.</param>
    /// <param name="createOutput">Makes the audio output, once the Library is open.</param>
    /// <exception cref="LibraryOpenException">The Library could not be opened; the settings stay open.</exception>
    public static KitaraModules Open(SettingsStore settings, string libraryFolder, string equaliserFolder, Func<IAudioOutput> createOutput, ILoggerFactory loggers)
    {
        // Read while the Library opens, and waited for: what resumes at the start has its curve from the first sample.
        // Not for long, though: a file on a dead network drive must not keep Kitara from starting. What is read later is still applied.
        var presets = new EqualiserPresetStore(equaliserFolder, loggers.CreateLogger<EqualiserPresetStore>());
        var presetsRead = Task.Run(presets.Reload);
        var library = SqliteLibrary.Open(libraryFolder, new TagReader(), loggers.CreateLogger<SqliteLibrary>(), probe: new FFmpegAudioProbe());
        if (!presetsRead.Wait(LongestWaitForPresets)) LogPresetsLate(loggers.CreateLogger<KitaraModules>(), equaliserFolder);
        return new KitaraModules(settings, library, presets, createOutput(), loggers);
    }

    /// <summary>Closes every module in the exit order; one that fails is logged and does not keep the others open.</summary>
    public void Dispose()
    {
        Try(_settings.Save, nameof(SettingsStore)); // first: the others can take a while when a drive hangs
        Close(_nowPlaying); // saves the list and where playback is, which needs the Library
        Close(_player);
        Close(_engine); // without the threads that such a drive holds up: they end with the process
        Close(_output);
        Close(_library);
        Close(_settings); // last: any part may still change a setting as it closes
    }

    private void Close(IDisposable module) => Try(module.Dispose, module.GetType().Name);

    private void Try(Action step, string module)
    {
        try
        {
            step();
        }
        catch (Exception ex)
        {
            LogCloseFailed(_logger, ex, module);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The equaliser presets in {Folder} are not read yet; Kitara starts without them")]
    private static partial void LogPresetsLate(ILogger logger, string folder);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Module} failed to close")]
    private static partial void LogCloseFailed(ILogger logger, Exception exception, string module);
}
