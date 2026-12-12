using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kitara.Settings;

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
    private static readonly JsonWriterOptions WriteOptions = new() { Indented = true };

    private readonly string _path;
    private readonly JsonObject _root;
    private bool _dirty;

    private SettingsFile(string path, JsonObject root)
    {
        _path = path;
        _root = root;
    }

    public string FilePath => _path;

    private string BackupPath => BackupPathOf(_path);

    public bool IsDirty => _dirty;

    /// <summary>
    /// Reads the file at <paramref name="path"/>. A missing file reads as empty, or as its backup
    /// when a save was cut off between swapping the files. A file that cannot be read is moved aside
    /// (renamed <c>….corrupted-&lt;time&gt;.json</c>) and its backup is read instead, or nothing:
    /// <paramref name="fallback"/> says which.
    /// </summary>
    public static SettingsFile Load(string path, SettingsFileSchema schema, TimeProvider time, out SettingsFallback? fallback, out Exception? damage)
    {
        fallback = null;
        damage = null;
        string backup = BackupPathOf(path);
        if (!File.Exists(path))
        {
            // A save swaps the files by renaming; cut off between the renames, only the backup is left.
            JsonObject? previous = File.Exists(backup) ? TryRead(backup, schema, out _) : null;
            return new SettingsFile(path, previous ?? NewRoot(schema));
        }

        if (TryRead(path, schema, out damage) is { } root) return new SettingsFile(path, root);

        MoveAside(path, time);
        if (File.Exists(backup) && TryRead(backup, schema, out _) is { } fromBackup)
        {
            fallback = SettingsFallback.Backup;
            return new SettingsFile(path, fromBackup);
        }

        fallback = SettingsFallback.Defaults;
        return new SettingsFile(path, NewRoot(schema));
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
        string temporary = _path + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            using (var writer = new Utf8JsonWriter(stream, WriteOptions)) _root.WriteTo(writer);
            stream.Flush(flushToDisk: true);
        }

        if (File.Exists(_path)) File.Replace(temporary, _path, BackupPath, ignoreMetadataErrors: true);
        else File.Move(temporary, _path);
        _dirty = false;
    }

    /// <summary>
    /// Renames the damaged file so it can be looked at later and is not read again. If the OS refuses,
    /// the file stays: the next save replaces it.
    /// </summary>
    private static void MoveAside(string path, TimeProvider time)
    {
        try
        {
            File.Move(path, CorruptedPathOf(path, time), overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Kept in place; the store has logged why the file could not be read.
        }
    }

    private static string BackupPathOf(string path) => path + ".bak";

    private static string CorruptedPathOf(string path, TimeProvider time) =>
        Path.Combine(Path.GetDirectoryName(path)!, $"{Path.GetFileNameWithoutExtension(path)}.corrupted-{time.GetUtcNow():yyyyMMdd-HHmmss-fff}.json");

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
