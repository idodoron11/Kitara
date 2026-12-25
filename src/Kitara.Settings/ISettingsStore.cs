namespace Kitara.Settings;

/// <summary>
/// Kitara's <b>Preferences</b> and <b>UI state</b>, read and changed by setting. Every change goes
/// through an edit: <see cref="BeginEdit"/> for a dialog's copy, <see cref="Set{T}"/> for one
/// direct change; each commit raises <see cref="Changed"/> once. Changes are saved 2 s after the
/// last one and on <see cref="IDisposable.Dispose"/>. Safe to use from any thread.
/// </summary>
public interface ISettingsStore : IDisposable
{
    /// <summary>
    /// Raised once per commit that changes at least one value, on the committing thread, after the
    /// values are in place.
    /// </summary>
    event EventHandler<SettingsChange>? Changed;

    /// <summary>
    /// What went wrong reading the files when the store opened: each file that could not be read and
    /// what was used instead. Empty when both read cleanly (or did not exist yet).
    /// </summary>
    IReadOnlyList<SettingsRecovery> Recoveries { get; }

    /// <summary>The setting's current value, or its <b>Default</b> when it has none.</summary>
    T Get<T>(Setting<T> setting);

    /// <summary>Changes one setting at once: an edit of that one value, committed.</summary>
    void Set<T>(Setting<T> setting, T value);

    /// <summary>A copy to change; nothing changes in the store until it is committed.</summary>
    ISettingsEdit BeginEdit();

    /// <summary>Writes every unsaved change now, without waiting for the pause.</summary>
    void Save();

    /// <summary>
    /// Writes the <b>Preferences</b> as they are now, unsaved changes included, to the file at
    /// <paramref name="path"/>: a settings snapshot. It is in the preferences file's format and never
    /// holds <b>UI state</b>.
    /// </summary>
    void SaveSnapshot(string path);

    /// <summary>
    /// Replaces every <b>Preference</b> with the snapshot's at <paramref name="path"/>: a
    /// <b>Preference</b> the snapshot does not hold goes back to its <b>Default</b>, and <b>UI state</b>
    /// stays as it is. The replaced <b>Preferences</b> are kept in a file beside the settings, so
    /// <see cref="UndoSnapshotLoad"/> can bring them back, also after a restart. Raises
    /// <see cref="Changed"/> as a commit does, and returns the same change (with no IDs when
    /// nothing changed). A changed ID needs a restart when its setting, as this store has read or
    /// changed it, says so.
    /// </summary>
    /// <exception cref="InvalidDataException">The file cannot be read as a settings snapshot; nothing changes.</exception>
    SettingsChange LoadSnapshot(string path);

    /// <summary>Whether a snapshot load can be undone: one was loaded and not undone yet.</summary>
    bool CanUndoSnapshotLoad { get; }

    /// <summary>
    /// Brings back the <b>Preferences</b> the last <see cref="LoadSnapshot"/> replaced, once. Raises
    /// <see cref="Changed"/> as a commit does, and returns the same change.
    /// </summary>
    /// <exception cref="InvalidOperationException">There is no load to undo (<see cref="CanUndoSnapshotLoad"/> is false).</exception>
    /// <exception cref="InvalidDataException">The kept <b>Preferences</b> can no longer be read; nothing changes.</exception>
    SettingsChange UndoSnapshotLoad();
}

/// <summary>A copy of the settings being changed, such as the Preferences dialog's. Committed once, or dropped.</summary>
public interface ISettingsEdit
{
    /// <summary>The value in this copy: its change if it has one, else the store's value.</summary>
    T Get<T>(Setting<T> setting);

    /// <summary>Changes the value in this copy only.</summary>
    void Set<T>(Setting<T> setting, T value);

    /// <summary>Whether any value in this copy differs from the store's.</summary>
    bool HasChanges { get; }

    /// <summary>Whether any value in this copy that differs from the store's takes effect only after a restart.</summary>
    bool RequiresRestart { get; }

    /// <summary>
    /// Puts this copy's changes into the store in one step and raises one <see cref="ISettingsStore.Changed"/>
    /// listing them. The copy stays usable: its values now match the store.
    /// </summary>
    void Commit();
}

/// <summary>One commit's changes.</summary>
/// <param name="ChangedIds">The IDs of the settings whose values changed, in the order they were set.</param>
/// <param name="RequiresRestart">Whether any of them takes effect only after a restart.</param>
public sealed record SettingsChange(IReadOnlyList<string> ChangedIds, bool RequiresRestart);

/// <summary>What the store used instead of a settings file it could not read.</summary>
public enum SettingsFallback
{
    /// <summary>The file's backup, from the save before.</summary>
    Backup,

    /// <summary>The <b>Defaults</b>: the backup could not be read either.</summary>
    Defaults,
}

/// <summary>A settings file that could not be read when the store opened, and what was used instead.</summary>
public sealed record SettingsRecovery(SettingScope Scope, SettingsFallback UsedInstead);
