using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Kitara.App.Theme;
using Kitara.Audio.Tests;
using Kitara.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kitara.App.Tests;

/// <summary>Following settings of a real settings store, on the UI thread and off it.</summary>
public sealed class SettingsFollowerTests : IDisposable
{
    private readonly string _folder = TestMedia.TempFolder();
    private readonly SettingsStore _settings;
    private readonly List<double> _sizes = [];

    public SettingsFollowerTests() => _settings = SettingsStore.Open(_folder, NullLogger<SettingsStore>.Instance);

    public void Dispose()
    {
        _settings.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private static void OnAnotherThread(Action action)
    {
        var thread = new Thread(() => action());
        thread.Start();
        thread.Join();
    }

    [AvaloniaFact]
    public void The_value_now_is_applied_at_once()
    {
        _settings.Set(FontSettings.Size, 18.0);
        using var follower = new SettingsFollower(_settings);

        follower.Follow(FontSettings.Size, _sizes.Add);

        Assert.Equal([18.0], _sizes);
    }

    [AvaloniaFact]
    public void A_change_made_while_the_first_value_is_applied_is_not_missed()
    {
        using var follower = new SettingsFollower(_settings);

        follower.Follow(FontSettings.Size, size =>
        {
            _sizes.Add(size);
            _settings.Set(FontSettings.Size, 18.0); // the second time it is no change
        });

        Assert.Equal([9.0, 18.0], _sizes);
    }

    [AvaloniaFact]
    public void A_change_on_the_UI_thread_is_applied_at_once_and_another_settings_change_is_not()
    {
        using var follower = new SettingsFollower(_settings);
        follower.Follow(FontSettings.Size, _sizes.Add);

        _settings.Set(FontSettings.Size, 18.0);
        _settings.Set(FontSettings.Family, "Inter");

        Assert.Equal([9.0, 18.0], _sizes);
    }

    [AvaloniaFact]
    public void Several_settings_followed_as_one_are_applied_once_for_each_change_of_any_of_them()
    {
        var fonts = new List<(string Family, double Size)>();
        using var follower = new SettingsFollower(_settings);
        follower.Follow([FontSettings.Family, FontSettings.Size], () => fonts.Add((_settings.Get(FontSettings.Family), _settings.Get(FontSettings.Size))));

        var edit = _settings.BeginEdit();
        edit.Set(FontSettings.Family, "Inter");
        edit.Set(FontSettings.Size, 18.0);
        edit.Commit();
        _settings.Set(FontSettings.Size, 12.0);
        _settings.Set(ThemeSettings.Mode, ThemeMode.KitaraDark);

        Assert.Equal([("", 9.0), ("Inter", 18.0), ("Inter", 12.0)], fonts);
    }

    [AvaloniaFact]
    public void After_disposal_no_setting_is_followed()
    {
        var modes = new List<ThemeMode>();
        var follower = new SettingsFollower(_settings);
        follower.Follow(FontSettings.Size, _sizes.Add);
        follower.Follow(ThemeSettings.Mode, modes.Add);

        follower.Dispose();
        _settings.Set(FontSettings.Size, 18.0);
        _settings.Set(ThemeSettings.Mode, ThemeMode.KitaraDark);

        Assert.Equal([9.0], _sizes);
        Assert.Equal([ThemeSettings.Mode.Default], modes);
    }

    [AvaloniaFact]
    public void After_disposal_the_settings_no_longer_hold_the_follower()
    {
        var watched = new WatchedSettings(_settings);
        var follower = new SettingsFollower(watched);
        follower.Follow(FontSettings.Size, _sizes.Add);
        follower.Follow(ThemeSettings.Mode, _ => { });
        Assert.Equal(2, watched.Subscribers);

        follower.Dispose();

        Assert.Equal(0, watched.Subscribers);
    }

    [AvaloniaFact]
    public void A_change_on_another_thread_is_applied_on_the_UI_thread()
    {
        var threads = new List<Thread>();
        using var follower = new SettingsFollower(_settings);
        follower.Follow(FontSettings.Size, size =>
        {
            _sizes.Add(size);
            threads.Add(Thread.CurrentThread);
        });

        OnAnotherThread(() => _settings.Set(FontSettings.Size, 18.0));
        Assert.Equal([9.0], _sizes);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal([9.0, 18.0], _sizes);
        Assert.All(threads, thread => Assert.Same(Thread.CurrentThread, thread));
    }

    [AvaloniaFact]
    public void A_change_still_waiting_for_the_UI_thread_applies_the_newest_value()
    {
        using var follower = new SettingsFollower(_settings);
        follower.Follow(FontSettings.Size, _sizes.Add);

        OnAnotherThread(() => _settings.Set(FontSettings.Size, 18.0));
        _settings.Set(FontSettings.Size, 12.0);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(12.0, _sizes[^1]);
    }

    [AvaloniaFact]
    public void A_change_still_waiting_for_the_UI_thread_is_dropped_by_disposal()
    {
        var follower = new SettingsFollower(_settings);
        follower.Follow(FontSettings.Size, _sizes.Add);

        OnAnotherThread(() => _settings.Set(FontSettings.Size, 18.0));
        follower.Dispose();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal([9.0], _sizes);
    }

    [AvaloniaFact]
    public void Off_the_UI_thread_each_value_is_applied_on_the_thread_that_follows_or_changes_it()
    {
        using var follower = new SettingsFollower(_settings, onUiThread: false);

        OnAnotherThread(() => follower.Follow(FontSettings.Size, _sizes.Add));
        Assert.Equal([9.0], _sizes);
        OnAnotherThread(() => _settings.Set(FontSettings.Size, 18.0));

        Assert.Equal([9.0, 18.0], _sizes); // without running the UI thread's jobs
    }

    /// <summary>The real settings, noting how many handlers listen to their changes.</summary>
    private sealed class WatchedSettings(ISettingsStore inner) : ISettingsStore
    {
        private EventHandler<SettingsChange>? _changed;

        public int Subscribers => _changed?.GetInvocationList().Length ?? 0;

        public event EventHandler<SettingsChange>? Changed
        {
            add
            {
                _changed += value;
                inner.Changed += value;
            }
            remove
            {
                _changed -= value;
                inner.Changed -= value;
            }
        }

        public IReadOnlyList<SettingsRecovery> Recoveries => inner.Recoveries;
        public bool CanUndoSnapshotLoad => inner.CanUndoSnapshotLoad;
        public T Get<T>(Setting<T> setting) => inner.Get(setting);
        public void Set<T>(Setting<T> setting, T value) => inner.Set(setting, value);
        public ISettingsEdit BeginEdit() => inner.BeginEdit();
        public void Save() => inner.Save();
        public void SaveSnapshot(string path) => inner.SaveSnapshot(path);
        public SettingsChange LoadSnapshot(string path) => inner.LoadSnapshot(path);
        public SettingsChange UndoSnapshotLoad() => inner.UndoSnapshotLoad();
        public void Dispose() => inner.Dispose();
    }
}
