using System.Globalization;
using Avalonia.Controls;
using Avalonia.Threading;
using Kitara.App.Controls.TrackList;
using Kitara.App.Features.Preferences;
using Kitara.App.Frame;
using Kitara.App.Localisation;
using Kitara.Audio;
using Kitara.Fields;
using Kitara.Library;
using Kitara.Platform;
using Kitara.Playback;
using Kitara.Settings;
using Kitara.Tags;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests;

/// <summary>
/// What tests of the main window stand on: the window and its view model over one real settings
/// store in the temporary folder, as the composition root builds them, and a <b>Library</b> the test
/// can fill. Exiting and the OS pickers are stood in for. Windows still open when the test ends are closed.
/// </summary>
public abstract class MainWindowTestBase : PlaybackTestBase
{
    protected readonly FakeApplicationExit _exit = new();
    protected readonly FakeFilePickers _pickers = new();

    /// <summary>The folder of the music that <see cref="AddMusicAsync"/> adds.</summary>
    protected readonly string _music;

    protected SettingsStore _settings;
    protected MainWindowViewModel _viewModel;

    /// <summary>The <b>Equaliser presets</b>, with the user's own in <see cref="EqualiserFolder"/>.</summary>
    protected EqualiserPresetStore _presets;

    private readonly ILibrary _shownLibrary;
    private readonly List<MainWindow> _windows = [];

    /// <param name="tagReader">What the <b>Library</b> reads tags with; the real one by default.</param>
    /// <param name="wrapLibrary">Puts a stand-in that watches the <b>Library</b> between it and the view model.</param>
    protected MainWindowTestBase(ITagReader? tagReader = null, Func<ILibrary, ILibrary>? wrapLibrary = null)
        : base(tagReader)
    {
        // The view model takes the UI thread's dispatcher. On another thread it can become that one's, and another UI test then never runs.
        Assert.True(SynchronizationContext.Current is AvaloniaSynchronizationContext, "A test of this class needs [AvaloniaFact] or [AvaloniaTheory].");
        _music = Directory.CreateDirectory(Path.Combine(_folder, "music")).FullName;
        _shownLibrary = wrapLibrary is null ? _library : wrapLibrary(_library);
        _settings = OpenSettings();
        _presets = OpenPresets();
        _viewModel = new MainWindowViewModel(_nowPlaying, _shownLibrary, _settings, _presets);
    }

    public override void Dispose()
    {
        foreach (var window in _windows.Where(w => w.IsVisible)) window.Close();
        _viewModel.Dispose();
        _settings.Dispose();
        base.Dispose();
    }

    protected static Languages English { get; } = Languages.For(CultureInfo.GetCultureInfo("en-GB"), pseudoLocaleListed: false);

    protected string SettingsFolder => Path.Combine(_folder, "settings");

    /// <summary>The folder of the user's own <b>Equaliser presets</b>; it is not there until a preset is saved.</summary>
    protected string EqualiserFolder => Path.Combine(_folder, "Equaliser");

    private EqualiserPresetStore OpenPresets()
    {
        var asEver = new EqualiserPresetStore(EqualiserFolder, NullLogger<EqualiserPresetStore>.Instance).ListFolder;
        var presets = new EqualiserPresetStore(EqualiserFolder, NullLogger<EqualiserPresetStore>.Instance)
        {
            ListFolder = folder =>
            {
                _heldPresets?.Hold();
                return asEver(folder);
            },
        };
        presets.Reload();
        return presets;
    }

    private volatile HeldPresets? _heldPresets;

    /// <summary>
    /// Has the presets be read, and that not end before this is disposed. A preset that is saved or deleted meanwhile waits for it, so
    /// a test can act before that is done.
    /// </summary>
    protected IDisposable HoldPresets()
    {
        Assert.True(Directory.Exists(EqualiserFolder), "without the folder nothing is read");
        var held = _heldPresets = new HeldPresets(() => _heldPresets = null);
        held.Read(_presets);
        return held;
    }

    private sealed class HeldPresets(Action onReleased) : IDisposable
    {
        private readonly ManualResetEventSlim _isReading = new(), _isReleased = new();
        private Task _read = Task.CompletedTask;

        public void Read(EqualiserPresetStore presets)
        {
            _read = Task.Run(presets.Reload);
            Assert.True(_isReading.Wait(TimeSpan.FromSeconds(10)), "timed out waiting until the presets are read");
        }

        public void Hold()
        {
            _isReading.Set();
            _isReleased.Wait();
        }

        public void Dispose()
        {
            onReleased();
            _isReleased.Set();
            _read.Wait();
        }
    }

    private SettingsStore OpenSettings() => SettingsStore.Open(SettingsFolder, NullLogger<SettingsStore>.Instance);

    /// <summary>Goes on as after a restart of Kitara: the settings and presets are read from their files again. Close the windows first.</summary>
    protected void ReopenSettings()
    {
        _viewModel.Dispose();
        _settings.Dispose();
        _settings = OpenSettings();
        _presets = OpenPresets();
        _viewModel = new MainWindowViewModel(_nowPlaying, _shownLibrary, _settings, _presets);
    }

    /// <summary>A main window that is not shown yet.</summary>
    /// <param name="os">The OS whose frame and <b>Hotkeys</b> it has; the running one by default.</param>
    /// <param name="sections">The sections of its Preferences dialog; without them it has no dialog, and no <b>Command</b> that opens it.</param>
    protected MainWindow CreateWindow(
        HostOs? os = null,
        double width = 1280,
        double height = 800,
        Func<MainWindow, IReadOnlyList<PreferencesSection>>? sections = null,
        IScrollWake? wake = null,
        IScreenList? screens = null)
    {
        MainWindow window = null!;
        window = new MainWindow
        {
            HostOs = os ?? Host.Os,
            DataContext = _viewModel,
            Width = width,
            Height = height,
            ScrollWake = wake ?? IScrollWake.None,
            ApplicationExit = _exit,
            Settings = _settings,
            ScreenList = screens,
            Preferences = sections is null ? null : new PreferencesDialog(new PreferencesContext(_settings, _exit, screens), () => sections(window)),
            ShowOpenFileDialog = _pickers.OpenFileAsync,
            ShowFolderDialog = _pickers.PickFolderAsync,
            ShowAddFilesDialog = _pickers.AddFilesAsync,
        };
        _windows.Add(window);
        return window;
    }

    /// <summary>Shows a main window, made as <see cref="CreateWindow"/> makes it.</summary>
    protected MainWindow ShowWindow(
        HostOs? os = null,
        double width = 1280,
        double height = 800,
        Func<MainWindow, IReadOnlyList<PreferencesSection>>? sections = null,
        IScrollWake? wake = null)
    {
        var window = CreateWindow(os, width, height, sections, wake);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    /// <summary>What the volume button's pop-up shows; only while it is open does it have a top level.</summary>
    protected static Control VolumePopup(Window window) => (Control)((Flyout)Part<Button>(window, "VolumeButton").Flyout!).Content!;

    /// <summary>Every section of the real app's Preferences dialog, in its order.</summary>
    /// <param name="listDevices">Reads the output devices of a computer that isn't this one, of which the first is the default one; by default it has two.</param>
    /// <param name="offersExclusive">Whether that computer offers exclusive mode; by default as this one.</param>
    /// <param name="forExclusive">Its devices for exclusive mode; by default the same.</param>
    protected static IReadOnlyList<PreferencesSection> AllSections(MainWindow window, Languages languages, Func<IReadOnlyList<AudioDevice>>? listDevices = null, bool? offersExclusive = null, IReadOnlyList<ExclusiveDevice>? forExclusive = null) =>
    [
        new LanguageSection(languages), new ThemeModeSection(), new FontSection(), new HotkeysSection(window.Commands, window.HostOs),
        new OutputDeviceSection(() =>
        {
            var devices = listDevices?.Invoke() ?? [new AudioDevice("1", "Speakers"), new AudioDevice("2", "Headphones")];
            var list = new AudioDeviceList(devices, devices.FirstOrDefault());
            return forExclusive is null ? list : list with { ForExclusive = forExclusive };
        }, offersExclusive ?? AudioDevice.SupportsExclusive),
        new OnStartupSection(), new SoundEffectsSection(window.Commands), new NowPlayingSection(window.Commands), new ShuffleSection(), new PlaybackSection(), new ConfirmCloseSection(),
    ];

    /// <summary>Gives the <b>Track</b> with this title an <b>Equaliser preset</b> of its own, as nothing in Kitara does yet; the <b>Library</b> does not say so.</summary>
    protected void SetEqualiserName(string title, string preset)
    {
        using var database = new SqliteConnection($"Data Source={Path.Combine(_library.Folder, SqliteLibrary.DatabaseFileName)};Pooling=False");
        database.Open();
        using var command = database.CreateCommand();
        command.CommandText = $"UPDATE track SET f{(int)FieldCode.EqualiserName} = '{preset}' WHERE f{(int)FieldCode.Title} = '{title}'";
        Assert.Equal(1, command.ExecuteNonQuery());
    }

    /// <summary>Adds the files in the music folder to the <b>Library</b> and waits until the track list shows <paramref name="count"/> <b>Tracks</b>.</summary>
    protected async Task AddMusicAsync(int count)
    {
        await _viewModel.TrackList.AddCommand.ExecuteAsync(new[] { _music });
        UiWaitUntil(() => _viewModel.TrackList.Rows.Count == count, $"the list shows {count} tracks");
        Dispatcher.UIThread.RunJobs();
    }
}
