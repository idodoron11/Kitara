using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kitara.Settings;

/// <summary>A loaded settings file, and what was used instead of it when it could not be read.</summary>
/// <param name="File">The file's values.</param>
/// <param name="Fallback">What was used instead; null when the file read cleanly or was not there.</param>
/// <param name="Damage">Why the file could not be read, when that is known.</param>
internal sealed record SettingsFileLoad(SettingsFile File, SettingsFallback? Fallback, Exception? Damage);

/// <summary>
/// One settings file: its values as raw JSON by setting ID, beside every key this build does not
/// know (kept and written back). Loaded with its format brought up to date; saved by writing a
/// temporary file and swapping it in, keeping the replaced file as the one backup. Not thread-safe:
/// the store serialises access.
/// </summary>
internal sealed class SettingsFile
{
    /// <summary>The key holding the file's format version.</summary>
    public const string VersionKey = "schemaVersion";

    private static readonly JsonDocumentOptions ReadOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };
    // The files are for people to read and edit, not for a web page: "+" and letters outside ASCII
    // are written as they are, not as \u escapes.
    private static readonly JsonWriterOptions WriteOptions = new() { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly string _path;
    private readonly JsonObject _root;
    private bool _dirty;
    private bool _damagedInPlace;

    private SettingsFile(string path, JsonObject root)
    {
        _path = path;
        _root = root;
    }

    public string FilePath => _path;

    private string BackupPath => BackupPathOf(_path);

    /// <summary>
    /// Reads the file at <paramref name="path"/>. A missing file reads as empty (a first start, or
    /// the user deleted it), unless a save was cut off while swapping the files: then the new file,
    /// still under its temporary name, is read, or else the backup. A file that cannot be read is
    /// moved aside (renamed <c>....corrupted-&lt;time&gt;.json</c>) and its backup is read instead, or
    /// nothing: the result's fallback says which.
    /// </summary>
    public static SettingsFileLoad Load(string path, SettingsFileSchema schema, TimeProvider time)
    {
        string backup = BackupPathOf(path);
        if (!File.Exists(path))
        {
            string temporary = TemporaryPathOf(path);
            if (!File.Exists(temporary)) return new(new SettingsFile(path, NewRoot(schema)), null, null);
            if (TryRead(temporary, schema, out _) is { } swapped) return new(new SettingsFile(path, swapped) { _dirty = true }, null, null);
            if (File.Exists(backup) && TryRead(backup, schema, out _) is { } previous) return new(new SettingsFile(path, previous), null, null);
            return new(new SettingsFile(path, NewRoot(schema)), SettingsFallback.Defaults, null);
        }

        if (TryRead(path, schema, out var damage) is { } root) return new(new SettingsFile(path, root), null, null);

        // A damaged file left in place must not become the backup at the next save.
        bool movedAside = MoveAside(path, time);
        if (File.Exists(backup) && TryRead(backup, schema, out _) is { } fromBackup)
        {
            // Dirty, so the restored values are written back in place at the next save.
            return new(new SettingsFile(path, fromBackup) { _dirty = true, _damagedInPlace = !movedAside }, SettingsFallback.Backup, damage);
        }

        return new(new SettingsFile(path, NewRoot(schema)) { _damagedInPlace = !movedAside }, SettingsFallback.Defaults, damage);
    }

    /// <summary>The setting's stored JSON, or null when it has its <b>Default</b>.</summary>
    public JsonNode? Get(string id) => _root[id];

    /// <summary>Stores <paramref name="value"/>, or removes the setting when it is null (back to its <b>Default</b>).</summary>
    public void Set(string id, JsonNode? value)
    {
        if (value is null)
        {
            _dirty |= _root.Remove(id);
            return;
        }

        _root[id] = value.DeepClone();
        _dirty = true;
    }

    /// <summary>Writes the file if it changed: a temporary file first, then swapped in, the old file kept as the backup.</summary>
    public void Save()
    {
        if (!_dirty) return;
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        string temporary = WriteTemporary(_root, _path);
        if (File.Exists(_path) && !_damagedInPlace) File.Replace(temporary, _path, BackupPath, ignoreMetadataErrors: true);
        else File.Move(temporary, _path, overwrite: true);
        _damagedInPlace = false;
        _dirty = false;
    }

    /// <summary>
    /// Writes the values as they are now, saved or not, to another file at <paramref name="path"/>
    /// (a temporary file first, then moved over it). This file itself is left as it is.
    /// </summary>
    public void CopyTo(string path) => File.Move(WriteTemporary(_root, path), path, overwrite: true);

    /// <summary>
    /// Reads another file in this format, such as a copy made with <see cref="CopyTo"/>, brought up
    /// to <paramref name="schema"/>'s version.
    /// </summary>
    /// <exception cref="InvalidDataException">The file is missing or cannot be read as a settings file.</exception>
    public static JsonObject ReadOther(string path, SettingsFileSchema schema) =>
        TryRead(path, schema, out var damage) ?? throw new InvalidDataException($"The settings file {path} could not be read.", damage);

    /// <summary>
    /// Replaces every value with those of <paramref name="root"/>, as if the file had been read from
    /// it, and returns the IDs whose stored values changed.
    /// </summary>
    public IReadOnlyList<string> ReplaceWith(JsonObject root)
    {
        var changed = root.Select(p => p.Key).Concat(_root.Select(p => p.Key)).Distinct(StringComparer.Ordinal)
            .Where(id => id != VersionKey && !JsonNode.DeepEquals(_root[id], root[id]))
            .ToList();
        _root.Clear();
        foreach (var (id, value) in root) _root[id] = value?.DeepClone();
        _dirty = true;
        return changed;
    }

    /// <summary>Writes <paramref name="root"/> to a temporary file beside <paramref name="path"/>, flushed to disk, and returns its path.</summary>
    private static string WriteTemporary(JsonObject root, string path)
    {
        string temporary = TemporaryPathOf(path);
        using var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None);
        using (var writer = new Utf8JsonWriter(stream, WriteOptions)) root.WriteTo(writer);
        stream.Flush(flushToDisk: true);
        return temporary;
    }

    /// <summary>
    /// Renames the damaged file so it can be looked at later and is not read again. If the OS refuses,
    /// the file stays, and the next save overwrites it without making it the backup.
    /// </summary>
    private static bool MoveAside(string path, TimeProvider time)
    {
        try
        {
            File.Move(path, CorruptedPathOf(path, time), overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false; // the store has logged why the file could not be read
        }
    }

    private static string BackupPathOf(string path) => path + ".bak";

    private static string TemporaryPathOf(string path) => path + ".tmp";

    private static string CorruptedPathOf(string path, TimeProvider time) =>
        Path.Combine(Path.GetDirectoryName(path)!, $"{Path.GetFileNameWithoutExtension(path)}.corrupted-{time.GetUtcNow().ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture)}.json");

    private static JsonObject NewRoot(SettingsFileSchema schema) => new() { [VersionKey] = schema.Version };

    /// <summary>The file's root object brought up to <paramref name="schema"/>'s version, or null when it cannot be read.</summary>
    private static JsonObject? TryRead(string path, SettingsFileSchema schema, out Exception? damage)
    {
        damage = null;
        try
        {
            if (JsonNode.Parse(File.ReadAllText(path), documentOptions: ReadOptions) is not JsonObject root)
            {
                throw new JsonException("The file's root is not a JSON object.");
            }

            _ = root.Count; // reads every property, so a duplicate key fails here and not later
            int version = root[VersionKey] is { } node ? node.GetValue<int>() : 0;
            Migrate(root, version, schema);
            return root;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            damage = ex;
            return null;
        }
    }

    /// <summary>
    /// Runs each step from the file's version up to the current one on the raw JSON. A file from a
    /// newer Kitara keeps its version, so that Kitara does not migrate its own values again.
    /// </summary>
    private static void Migrate(JsonObject root, int version, SettingsFileSchema schema)
    {
        for (; version < schema.Version; version++)
        {
            foreach (var step in schema.Migrations.Where(m => m.FromVersion == version)) step.Apply(root);
            root[VersionKey] = version + 1;
        }
    }
}
