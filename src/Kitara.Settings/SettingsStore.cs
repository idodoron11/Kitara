using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace Kitara.Settings;

/// <summary>
/// The settings store over one folder, holding the preferences file and the <b>UI state</b> file
/// (<see cref="PreferencesFileName"/>, <see cref="UiStateFileName"/>). Each file holds only the
/// values that differ from their <b>Default</b>; see <see cref="ISettingsStore"/>.
/// </summary>
public sealed partial class SettingsStore : ISettingsStore
{
    public const string PreferencesFileName = "preferences.json";
    public const string UiStateFileName = "ui-state.json";

    /// <summary>The file that keeps the <b>Preferences</b> a snapshot load replaced, until the load is undone.</summary>
    public const string BeforeSnapshotLoadFileName = "preferences.before-snapshot-load.json";

    /// <summary>How long the store waits after the last change before it saves.</summary>
    public static readonly TimeSpan SaveDelay = TimeSpan.FromSeconds(2);

    private readonly Lock _gate = new();
    private readonly SettingsFile _preferences;
    private readonly SettingsFile _uiState;
    private readonly ITimer _saveTimer;
    private readonly ILogger<SettingsStore> _logger;
    private readonly string _beforeSnapshotLoadPath;
    private readonly SettingsFileSchema _preferencesSchema;
    // The settings read or changed through this store, by ID: what a snapshot load knows about restarts.
    private readonly ConcurrentDictionary<string, Setting> _known = new(StringComparer.Ordinal);
    private bool _disposed;

    private SettingsStore(string folder, SettingsFileSchema preferencesSchema, SettingsFile preferences, SettingsFile uiState, IReadOnlyList<SettingsRecovery> recoveries, TimeProvider time, ILogger<SettingsStore> logger)
    {
        _beforeSnapshotLoadPath = Path.Combine(folder, BeforeSnapshotLoadFileName);
        _preferencesSchema = preferencesSchema;
        _preferences = preferences;
        _uiState = uiState;
        Recoveries = [.. recoveries];
        _logger = logger;
        _saveTimer = time.CreateTimer(_ => SaveQuietly(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>
    /// Opens the settings kept in <paramref name="folder"/> (created on the first save). A file that
    /// cannot be read falls back to its backup, then to the <b>Defaults</b>; each fallback is logged
    /// and listed in <see cref="Recoveries"/>.
    /// </summary>
    /// <param name="time">The clock behind the save delay; the system clock when null.</param>
    /// <param name="schema">The files' formats; <see cref="SettingsSchema.Current"/> when null.</param>
    public static SettingsStore Open(string folder, ILogger<SettingsStore> logger, TimeProvider? time = null, SettingsSchema? schema = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        ArgumentNullException.ThrowIfNull(logger);
        time ??= TimeProvider.System;
        schema ??= SettingsSchema.Current;
        var recoveries = new List<SettingsRecovery>();
        var preferences = LoadFile(Path.Combine(folder, PreferencesFileName), SettingScope.Preferences, schema.Preferences, time, logger, recoveries);
        var uiState = LoadFile(Path.Combine(folder, UiStateFileName), SettingScope.UiState, schema.UiState, time, logger, recoveries);
        return new SettingsStore(folder, schema.Preferences, preferences, uiState, recoveries, time, logger);
    }

    public event EventHandler<SettingsChange>? Changed;

    public IReadOnlyList<SettingsRecovery> Recoveries { get; }

    public T Get<T>(Setting<T> setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        Remember(setting);
        JsonNode? stored;
        lock (_gate) stored = FileOf(setting).Get(setting.Id)?.DeepClone();
        return Read(setting, stored);
    }

    public void Set<T>(Setting<T> setting, T value)
    {
        var edit = BeginEdit();
        edit.Set(setting, value);
        edit.Commit();
    }

    public ISettingsEdit BeginEdit() => new Edit(this);

    public void Save()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _saveTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _preferences.Save();
            _uiState.Save();
        }
    }

    public void SaveSnapshot(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _preferences.CopyTo(path);
        }
    }

    public SettingsChange LoadSnapshot(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var snapshot = SettingsFile.ReadOther(path, _preferencesSchema);
        return ReplacePreferences(snapshot, keepReplaced: true);
    }

    public bool CanUndoSnapshotLoad => File.Exists(_beforeSnapshotLoadPath);

    public SettingsChange UndoSnapshotLoad()
    {
        if (!CanUndoSnapshotLoad) throw new InvalidOperationException("No settings snapshot load is left to undo.");
        var replaced = SettingsFile.ReadOther(_beforeSnapshotLoadPath, _preferencesSchema);
        var change = ReplacePreferences(replaced, keepReplaced: false);
        File.Delete(_beforeSnapshotLoadPath);
        return change;
    }

    /// <summary>
    /// Puts <paramref name="root"/> in place of the preferences file's values, first keeping the
    /// values it replaces when <paramref name="keepReplaced"/>, and raises one change.
    /// </summary>
    private SettingsChange ReplacePreferences(JsonObject root, bool keepReplaced)
    {
        SettingsChange change;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (keepReplaced)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_beforeSnapshotLoadPath)!);
                _preferences.CopyTo(_beforeSnapshotLoadPath);
            }

            var changedIds = _preferences.ReplaceWith(root);
            change = new SettingsChange(changedIds, changedIds.Any(id => _known.TryGetValue(id, out var setting) && setting.RequiresRestart));
            if (changedIds.Count == 0) return change;
            _saveTimer.Change(SaveDelay, Timeout.InfiniteTimeSpan);
        }

        Changed?.Invoke(this, change);
        return change;
    }

    private void Remember(Setting setting) => _known.TryAdd(setting.Id, setting);

    /// <summary>Saves what is unsaved (Kitara's exit), then stops.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _saveTimer.Dispose();
            SaveQuietly();
            _disposed = true;
        }
    }

    private static SettingsFile LoadFile(string path, SettingScope scope, SettingsFileSchema schema, TimeProvider time, ILogger<SettingsStore> logger, List<SettingsRecovery> recoveries)
    {
        var load = SettingsFile.Load(path, schema, time);
        if (load.Fallback is { } usedInstead)
        {
            LogFileDamaged(logger, path, usedInstead, load.Damage);
            recoveries.Add(new SettingsRecovery(scope, usedInstead));
        }

        return load.File;
    }

    private SettingsFile FileOf(Setting setting) => setting.Scope == SettingScope.Preferences ? _preferences : _uiState;

    /// <summary>The value in <paramref name="stored"/>, or the <b>Default</b> when there is none or it no longer reads as a <typeparamref name="T"/>.</summary>
    private T Read<T>(Setting<T> setting, JsonNode? stored)
    {
        if (stored is null) return setting.Default;
        try
        {
            return stored.Deserialize(setting.Json) is { } value ? value : setting.Default;
        }
        catch (JsonException ex)
        {
            LogValueUnreadable(_logger, setting.Id, ex);
            return setting.Default;
        }
    }

    /// <summary>What a file stores for <paramref name="value"/>: its JSON, or null when it equals the <b>Default</b>.</summary>
    private static JsonNode? ToStored<T>(Setting<T> setting, T value)
    {
        var node = JsonSerializer.SerializeToNode(value, setting.Json);
        return JsonNode.DeepEquals(node, JsonSerializer.SerializeToNode(setting.Default, setting.Json)) ? null : node;
    }

    private void Commit(IReadOnlyList<(Setting Setting, JsonNode? Stored)> changes)
    {
        var changedIds = new List<string>();
        bool requiresRestart = false;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            foreach (var (setting, stored) in changes)
            {
                var file = FileOf(setting);
                if (JsonNode.DeepEquals(file.Get(setting.Id), stored)) continue;
                file.Set(setting.Id, stored);
                changedIds.Add(setting.Id);
                requiresRestart |= setting.RequiresRestart;
            }

            if (changedIds.Count == 0) return;
            _saveTimer.Change(SaveDelay, Timeout.InfiniteTimeSpan);
        }

        Changed?.Invoke(this, new SettingsChange([.. changedIds], requiresRestart));
    }

    /// <summary>Saves without throwing: a save that fails is logged, and the values stay unsaved for the next try.</summary>
    private void SaveQuietly()
    {
        lock (_gate)
        {
            if (_disposed) return;
            foreach (var file in new[] { _preferences, _uiState })
            {
                try
                {
                    file.Save();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    LogSaveFailed(_logger, file.FilePath, ex);
                }
            }
        }
    }

    /// <summary>A copy of the settings being changed: changes by setting, in the order first set.</summary>
    private sealed class Edit(SettingsStore store) : ISettingsEdit
    {
        private readonly List<(Setting Setting, JsonNode? Stored)> _changes = [];

        public bool HasChanges => Differing().Any();

        public bool RequiresRestart => Differing().Any(setting => setting.RequiresRestart);

        /// <summary>The settings whose value in this copy differs from the store's.</summary>
        private List<Setting> Differing()
        {
            lock (store._gate)
            {
                return [.. _changes.Where(c => !JsonNode.DeepEquals(store.FileOf(c.Setting).Get(c.Setting.Id), c.Stored)).Select(c => c.Setting)];
            }
        }

        public T Get<T>(Setting<T> setting)
        {
            ArgumentNullException.ThrowIfNull(setting);
            store.Remember(setting);
            int index = IndexOf(setting);
            return index < 0 ? store.Get(setting) : store.Read(setting, _changes[index].Stored?.DeepClone());
        }

        public void Set<T>(Setting<T> setting, T value)
        {
            ArgumentNullException.ThrowIfNull(setting);
            store.Remember(setting);
            var change = (setting as Setting, ToStored(setting, value));
            int index = IndexOf(setting);
            if (index < 0) _changes.Add(change);
            else _changes[index] = change;
        }

        public void Commit()
        {
            store.Commit(_changes);
            _changes.Clear();
        }

        private int IndexOf(Setting setting) => _changes.FindIndex(c => c.Setting.Id == setting.Id);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The settings file {Path} could not be read; using {UsedInstead} instead")]
    private static partial void LogFileDamaged(ILogger logger, string path, SettingsFallback usedInstead, Exception? exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The stored value of setting {Id} could not be read; using its default")]
    private static partial void LogValueUnreadable(ILogger logger, string id, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The settings in {Path} could not be saved; they stay unsaved until the next try")]
    private static partial void LogSaveFailed(ILogger logger, string path, Exception exception);
}
