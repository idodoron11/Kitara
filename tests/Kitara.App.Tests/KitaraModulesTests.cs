using Kitara.App.Theme;
using Kitara.Audio;
using Kitara.Audio.Tests;
using Kitara.Library;
using Kitara.Playback;
using Kitara.Settings;
using Kitara.Tags.Tests;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests;

/// <summary>Kitara's modules opened, closed in the exit order and opened again over the same folders.</summary>
public sealed class KitaraModulesTests : IDisposable
{
    private readonly string _folder = TestMedia.TempFolder();
    private KitaraModules? _modules;

    public void Dispose()
    {
        _modules?.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    private (KitaraModules Modules, SettingsStore Settings) Open()
    {
        var settings = SettingsStore.Open(Path.Combine(_folder, "settings"), NullLogger<SettingsStore>.Instance);
        _modules = KitaraModules.Open(settings, Path.Combine(_folder, "library"), () => new CaptureAudioOutput(), NullLoggerFactory.Instance);
        return (_modules, settings);
    }

    [Fact]
    public async Task What_is_saved_at_exit_survives_a_reopen()
    {
        var path = TaggedMedia.Mp3(_folder, "song.mp3", new TestTags(Title: "Song"));
        var (modules, settings) = Open();
        await modules.NowPlaying.PlayFileAsync(path);
        using (var sought = new ManualResetEventSlim())
        {
            modules.NowPlaying.Changed += (_, s) => { if (s.State == PlayerState.Paused && s.Position == TimeSpan.FromSeconds(2)) sought.Set(); };
            modules.NowPlaying.Pause();
            modules.NowPlaying.Seek(TimeSpan.FromSeconds(2));
            Assert.True(sought.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        }

        settings.Set(FontSettings.Size, 17);
        modules.Dispose();

        (modules, settings) = Open();
        var saved = await modules.Library.ReadNowPlayingAsync(TestContext.Current.CancellationToken);
        Assert.Equal([new SavedEntry(null, path)], saved.Entries);
        Assert.Equal(new SavedPlayback(0, path, TimeSpan.FromSeconds(2), SavedPlaybackState.Paused), saved.Playback);
        Assert.Equal(17, settings.Get(FontSettings.Size));
    }

    [Fact]
    public void A_library_that_cannot_be_opened_leaves_the_settings_open_and_makes_no_output()
    {
        Open();
        using var settings = SettingsStore.Open(Path.Combine(_folder, "other settings"), NullLogger<SettingsStore>.Instance);

        Assert.Throws<LibraryOpenException>(() => KitaraModules.Open(
            settings, _modules!.Library.Folder, () => throw new InvalidOperationException("an output was made"), NullLoggerFactory.Instance));

        settings.Set(FontSettings.Size, 17);
        Assert.Equal(17, settings.Get(FontSettings.Size));
    }
}
