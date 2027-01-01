using System.Collections.Concurrent;
using Kitara.App.Features.Equaliser;
using Kitara.App.Features.NowPlaying;
using Kitara.App.Features.Startup;
using Kitara.App.Features.Volume;
using Kitara.App.Theme;
using Kitara.Audio;
using Kitara.Audio.Tests;
using Kitara.Library;
using Kitara.Playback;
using Kitara.Settings;
using Kitara.Settings.Tests;
using Kitara.Tags;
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

    /// <param name="settingsTime">What times the saves of the settings; null for the system's clock.</param>
    private (KitaraModules Modules, SettingsStore Settings) Open(TimeProvider? settingsTime = null)
    {
        var settings = SettingsStore.Open(Path.Combine(_folder, "settings"), NullLogger<SettingsStore>.Instance, settingsTime);
        _modules = KitaraModules.Open(settings, Path.Combine(_folder, "library"), Path.Combine(_folder, "Equaliser"), () => new CaptureAudioOutput(), NullLoggerFactory.Instance);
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

        // Only the Library: Now Playing would start stopped, and save that.
        using (var library = SqliteLibrary.Open(Path.Combine(_folder, "library"), new TagReader(), NullLogger<SqliteLibrary>.Instance))
        {
            var saved = await library.ReadNowPlayingAsync(TestContext.Current.CancellationToken);
            Assert.Equal([new SavedEntry(null, path)], saved.Entries);
            Assert.Equal(new SavedPlayback(0, path, TimeSpan.FromSeconds(2), SavedPlaybackState.Paused), saved.Playback);
        }

        (modules, settings) = Open();
        await modules.NowPlaying.QueueLastAsync([]); // it has started
        Assert.Equal(path, modules.NowPlaying.Current.Playing?.Entry.Path);
        Assert.Equal(17, settings.Get(FontSettings.Size));
    }

    [Fact]
    public async Task Settings_are_saved_before_anything_that_can_wait_for_a_drive_closes()
    {
        var path = TaggedMedia.Mp3(_folder, "song.mp3", new TestTags(Title: "Song"));
        var (modules, settings) = Open(new FakeTime()); // which stands still: nothing is saved after a while
        using var hangs = new ManualResetEventSlim();
        using var goesOn = new ManualResetEventSlim();
        modules.NowPlaying.Changed += (_, _) => // on Now Playing's thread, which closing waits for first
        {
            hangs.Set();
            goesOn.Wait(TimeSpan.FromSeconds(20));
        };
        var playing = modules.NowPlaying.PlayFileAsync(path);
        Assert.True(hangs.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        settings.Set(FontSettings.Size, 17);

        var closing = Task.Run(modules.Dispose, TestContext.Current.CancellationToken);

        var file = Path.Combine(_folder, "settings", SettingsStore.PreferencesFileName); // the first save makes it
        var isSaved = SpinWait.SpinUntil(() => File.Exists(file), TimeSpan.FromSeconds(10));
        Assert.False(closing.IsCompleted);
        goesOn.Set();
        await closing;
        await playing;
        Assert.True(isSaved);
    }

    /// <summary>The place is one that was never reached: it is saved as the user asked for it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_drive_that_never_answers_keeps_neither_the_list_from_being_saved_nor_Kitara_from_closing(bool hangsInSeek)
    {
        var path = TestMedia.WriteToneWav(_folder, "song.wav", 48000, 30 * 48000);
        var (modules, _) = Open();
        using var never = new ManualResetEventSlim();
        var late = new ConcurrentBag<Thread>();
        try
        {
            if (hangsInSeek)
            {
                await modules.NowPlaying.PlayFileAsync(path);
                await WaitForAsync(modules.NowPlaying, s => s.State == PlayerState.Playing);
            }

            void Hang(string _)
            {
                late.Add(Thread.CurrentThread);
                never.Wait(TimeSpan.FromSeconds(60));
            }

            modules.Engine.Reading = modules.Engine.Opening = Hang;
            ((NowPlaying)modules.NowPlaying).AskingDisk = Hang;
            if (!hangsInSeek) _ = modules.NowPlaying.PlayFileAsync(path);
            modules.NowPlaying.Seek(TimeSpan.FromSeconds(20));
            await WaitForAsync(modules.NowPlaying, s => s is { State: PlayerState.Playing, Position.TotalSeconds: 20 });

            var waits = new WaitsInVain(modules.Engine.Patience, ((NowPlaying)modules.NowPlaying).Patience);
            await Task.Run(modules.Dispose, TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken); // a guard: the drive stays away longer

            // It is to close within 2 s. What a clock says depends on how busy the computer is, so this counts how long it may wait for the drive at most: in Now Playing, in the
            // player, and for the threads to end.
            var most = 3 * modules.Engine.Patience.Each.TotalMilliseconds;
            Assert.InRange(waits.Total, 1, most);
            var others = Player.ClosingLimit + NowPlaying.LongestWaitForCurve; // for the sound to be cut, and for the curve of a next Track
            Assert.InRange(most + others.TotalMilliseconds, 0, 2000);

            using var library = SqliteLibrary.Open(Path.Combine(_folder, "library"), new TagReader(), NullLogger<SqliteLibrary>.Instance);
            var saved = await library.ReadNowPlayingAsync(TestContext.Current.CancellationToken);
            Assert.Equal([new SavedEntry(null, path)], saved.Entries);
            Assert.Equal(new SavedPlayback(0, path, TimeSpan.FromSeconds(20), SavedPlaybackState.Playing), saved.Playback);
        }
        finally
        {
            never.Set();
            // The folder is deleted next. Those that were still to open the file do so only now, and the one that waits for another to close it comes last.
            Assert.All(late, thread => Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "timed out waiting for a late thread"));
            Assert.True(SpinWait.SpinUntil(() => IsClosed(path), TimeSpan.FromSeconds(20)), "timed out waiting until the file is closed");
        }
    }

    private static bool IsClosed(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>Takes the next frames that play, as many as fit: right after a seek they may still be decoding.</summary>
    private static void Fill(CaptureAudioOutput output, float[] samples)
    {
        var taken = 0;
        Assert.True(SpinWait.SpinUntil(() => (taken += output.Drain(samples.AsSpan(taken * 2))) == samples.Length / 2, TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task What_resumes_at_start_up_plays_at_the_saved_volume_from_its_first_frame()
    {
        var path = TestMedia.WriteToneWav(_folder, "song.wav", 48000, 3 * 48000);
        var (modules, settings) = Open();
        await modules.NowPlaying.PlayFileAsync(path);
        modules.NowPlaying.Seek(TimeSpan.FromSeconds(1));
        await WaitForAsync(modules.NowPlaying, s => s.Position == TimeSpan.FromSeconds(1));
        settings.Set(StartAndCloseSettings.ResumePlayback, true);
        settings.Set(VolumeSettings.Level, 0.5);
        settings.Set(VolumeSettings.Logarithmic, true);
        modules.Dispose();

        var output = new CaptureAudioOutput();
        settings = SettingsStore.Open(Path.Combine(_folder, "settings"), NullLogger<SettingsStore>.Instance);
        _modules = KitaraModules.Open(settings, Path.Combine(_folder, "library"), Path.Combine(_folder, "Equaliser"), () => output, NullLoggerFactory.Instance);
        await WaitForAsync(_modules.NowPlaying, s => s.State == PlayerState.Playing);

        var samples = new float[4800 * 2];
        Fill(output, samples);
        Assert.InRange(samples.Max(), 0.01, 0.041); // at most a tenth of the tone's 0.4, still fading in
        Fill(output, samples);
        Fill(output, samples);
        Assert.InRange(samples.Max(), 0.03, 0.041);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_resumes_at_start_up_plays_through_the_equaliser(bool isOwnPreset)
    {
        // A constant level, on which only the pre-amplifier acts.
        var path = TestMedia.WriteWav(_folder, "level.wav", 48000, 3 * 48000, _ => (13107, 13107));
        var (modules, settings) = Open();
        await modules.NowPlaying.PlayFileAsync(path);
        modules.NowPlaying.Seek(TimeSpan.FromSeconds(1));
        await WaitForAsync(modules.NowPlaying, s => s.Position == TimeSpan.FromSeconds(1));
        settings.Set(StartAndCloseSettings.ResumePlayback, true);
        settings.Set(EqualiserSettings.IsOn, true);
        settings.Set(EqualiserSettings.Preset, isOwnPreset ? "Mine" : "Bass Booster");
        if (isOwnPreset) modules.EqualiserPresets.Save("Mine", new EqualiserCurve(-6, new double[15]));
        modules.Dispose();

        var output = new CaptureAudioOutput();
        settings = SettingsStore.Open(Path.Combine(_folder, "settings"), NullLogger<SettingsStore>.Instance);
        _modules = KitaraModules.Open(settings, Path.Combine(_folder, "library"), Path.Combine(_folder, "Equaliser"), () => output, NullLoggerFactory.Instance);
        await WaitForAsync(_modules.NowPlaying, s => s.State == PlayerState.Playing);

        Fill(output, new float[24_000 * 2]); // fading in, and the filters settling
        var samples = new float[480 * 2];
        Fill(output, samples);
        Assert.All(samples, sample => Assert.Equal(0.4 * 0.501187, sample, 1e-3)); // its pre-amplifier is at −6 dB
    }

    [Theory]
    [InlineData(0, 44100)] // in shared mode
    [InlineData(96000, 96000)]
    public async Task What_resumes_at_start_up_plays_on_the_saved_device_at_the_saved_rate(int rate, int expected)
    {
        var path = TestMedia.WriteToneWav(_folder, "song.wav", 48000, 3 * 48000);
        var (modules, settings) = Open();
        await modules.NowPlaying.PlayFileAsync(path);
        modules.NowPlaying.Seek(TimeSpan.FromSeconds(1));
        await WaitForAsync(modules.NowPlaying, s => s.Position == TimeSpan.FromSeconds(1));
        settings.Set(StartAndCloseSettings.ResumePlayback, true);
        settings.Set(NowPlayingSettings.OutputDevice, new AudioDevice("2", "Headphones"));
        if (rate != 0) settings.Set(NowPlayingSettings.OutputMode, OutputMode.Exclusive);
        settings.Set(NowPlayingSettings.ResampleTo, rate);
        modules.Dispose();

        var headphones = new CaptureDevice(new AudioDevice("2", "Headphones"), 44100);
        var output = new CaptureAudioOutput { Devices = [new(new AudioDevice("1", "Speakers"), 48000), headphones] };
        settings = SettingsStore.Open(Path.Combine(_folder, "settings"), NullLogger<SettingsStore>.Instance);
        _modules = KitaraModules.Open(settings, Path.Combine(_folder, "library"), Path.Combine(_folder, "Equaliser"), () => output, NullLoggerFactory.Instance);
        await WaitForAsync(_modules.NowPlaying, s => s.State == PlayerState.Playing);

        Assert.Equal((headphones, expected), (output.OpenDevice, output.Format.SampleRate));
    }

    [Theory]
    [InlineData(true, 250)]
    [InlineData(false, 50)]
    public async Task What_resumes_at_start_up_fades_in_as_the_preference_says(bool smooth, int milliseconds)
    {
        var path = TestMedia.WriteToneWav(_folder, "song.wav", 48000, 3 * 48000);
        var (modules, settings) = Open();
        await modules.NowPlaying.PlayFileAsync(path);
        modules.NowPlaying.Seek(TimeSpan.FromSeconds(1));
        await WaitForAsync(modules.NowPlaying, s => s.Position == TimeSpan.FromSeconds(1));
        settings.Set(StartAndCloseSettings.ResumePlayback, true);
        settings.Set(NowPlayingSettings.SmoothFades, smooth);
        modules.Dispose();

        var output = new CaptureAudioOutput();
        settings = SettingsStore.Open(Path.Combine(_folder, "settings"), NullLogger<SettingsStore>.Instance);
        _modules = KitaraModules.Open(settings, Path.Combine(_folder, "library"), Path.Combine(_folder, "Equaliser"), () => output, NullLoggerFactory.Instance);
        await WaitForAsync(_modules.NowPlaying, s => s.State == PlayerState.Playing);

        // The loudest sample of the 440 Hz tone, over 5 ms at half the time and from its end on.
        float Peak()
        {
            var samples = new float[240 * 2];
            Fill(output, samples);
            return samples.Max();
        }

        var peaks = Enumerable.Range(0, (milliseconds / 5) + 1).Select(_ => Peak()).ToArray();
        Assert.Equal(0.2, peaks[(milliseconds / 10) - 1], 0.03);
        Assert.Equal(0.4, peaks[^1], 0.001);
    }

    public static TheoryData<Setting<bool>?, bool, PlayerState> Restarts => new()
    {
        { null, true, PlayerState.Stopped },
        { StartAndCloseSettings.ResumePosition, true, PlayerState.Paused },
        { StartAndCloseSettings.ResumePlayback, true, PlayerState.Playing },
        { StartAndCloseSettings.ResumePlayback, false, PlayerState.Paused },
        { StartAndCloseSettings.ClearListOnRestart, true, PlayerState.NoFile },
    };

    [Theory]
    [MemberData(nameof(Restarts), DisableDiscoveryEnumeration = true)]
    public async Task Kitara_closed_at_1_23_starts_as_the_start_up_choice_says(Setting<bool>? choice, bool isPlaying, PlayerState expected)
    {
        var at = new TimeSpan(0, 1, 23);
        var path = TestMedia.WriteToneWav(_folder, "song.wav", 8000, 120 * 8000);
        var (modules, settings) = Open();
        await modules.NowPlaying.PlayFileAsync(path);
        if (!isPlaying) modules.NowPlaying.Pause();
        modules.NowPlaying.Seek(at);
        await WaitForAsync(modules.NowPlaying, s => s.Position == at);
        if (choice is not null) settings.Set(choice, true); // applies at the next start
        Assert.Equal(isPlaying ? PlayerState.Playing : PlayerState.Paused, modules.NowPlaying.Current.State);
        modules.Dispose();

        (modules, _) = Open();

        await modules.NowPlaying.PlayRandomAsync([]); // the start has run
        await WaitForAsync(modules.NowPlaying, s => s.State == expected);
        var now = modules.NowPlaying.Current;
        Assert.Equal(expected == PlayerState.NoFile ? null : path, now.Playing?.Entry.Path);
        Assert.Equal(expected is PlayerState.Paused or PlayerState.Playing ? at : TimeSpan.Zero, now.Position);
    }

    private static async Task WaitForAsync(INowPlaying nowPlaying, Func<NowPlayingSnapshot, bool> match)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!match(nowPlaying.Current))
        {
            Assert.True(DateTime.UtcNow < deadline, $"still {nowPlaying.Current.State} at {nowPlaying.Current.Position}");
            await Task.Delay(1, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public void A_library_that_cannot_be_opened_leaves_the_settings_open_and_makes_no_output()
    {
        Open();
        using var settings = SettingsStore.Open(Path.Combine(_folder, "other settings"), NullLogger<SettingsStore>.Instance);

        Assert.Throws<LibraryOpenException>(() => KitaraModules.Open(
            settings, _modules!.Library.Folder, Path.Combine(_folder, "Equaliser"), () => throw new InvalidOperationException("an output was made"), NullLoggerFactory.Instance));

        settings.Set(FontSettings.Size, 17);
        Assert.Equal(17, settings.Get(FontSettings.Size));
    }
}
