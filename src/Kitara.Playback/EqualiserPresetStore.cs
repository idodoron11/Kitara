using System.Text;
using Kitara.Audio;
using Microsoft.Extensions.Logging;

namespace Kitara.Playback;

/// <summary>
/// The <b>Equaliser presets</b> to choose from: those that come with Kitara, and the user's own, each an <c>.sde</c>
/// file in one folder. An own one takes the place of a built-in one with the same name. The folder is not
/// watched: <see cref="Reload"/> takes in what was copied there or deleted. Every member may be used from any
/// thread; <see cref="Reload"/>, <see cref="Save"/> and <see cref="Delete"/> wait for the disk.
/// </summary>
public sealed partial class EqualiserPresetStore
{
    private readonly string _folder;
    private readonly ILogger<EqualiserPresetStore> _logger;
    private readonly Lock _disk = new(); // one of Reload, Save and Delete at a time
    private volatile Presets _presets = new([]);
    private HashSet<string> _reported = []; // what is wrong in the folder and in the log already

    /// <param name="folder">The folder of the user's own; it need not exist, and none is read before the first <see cref="Reload"/>.</param>
    public EqualiserPresetStore(string folder, ILogger<EqualiserPresetStore> logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        ArgumentNullException.ThrowIfNull(logger);
        _folder = folder;
        _logger = logger;
    }

    /// <summary>Moves a finished file over the one at its place. Tests put themselves before and after it.</summary>
    internal Action<string, string> MoveIntoPlace { get; init; } = (from, to) => File.Move(from, to, overwrite: true);

    /// <summary>Lists the preset files in a folder. Tests let it fail, as rights can't make it fail for every account.</summary>
    internal Func<string, IEnumerable<string>> ListFolder { get; init; } = folder => Directory.EnumerateFiles(
        folder,
        "*" + EqualiserPresetFile.Extension,
        new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, AttributesToSkip = 0, IgnoreInaccessible = false });

    /// <summary>Raised when <see cref="All"/> has changed, on the thread that changed it.</summary>
    public event EventHandler? Changed;

    /// <summary>Every preset, by name. The same list until something changes.</summary>
    public IReadOnlyList<EqualiserPreset> All => _presets.All;

    /// <summary>The preset with exactly this name, or null.</summary>
    public EqualiserPreset? Find(string name) => All.FirstOrDefault(p => p.Name == name);

    /// <summary>Whether the preset with this name is one of the user's own, which can be deleted.</summary>
    public bool IsOwn(string name) => _presets.Own.Any(p => p.Preset.Name == name);

    /// <summary>
    /// Reads the user's own presets again. A file that holds none is logged and left out. One that can't be read now, as
    /// while a sync program holds it, is logged and its preset stays as it was. No file is ever changed.
    /// </summary>
    public void Reload()
    {
        bool hasChanged;
        lock (_disk) hasChanged = Read(_presets.Own);
        if (hasChanged) Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Reads the folder. <paramref name="before"/> stands in for what is there and can't be read now.</summary>
    /// <returns>Whether <see cref="All"/> has changed.</returns>
    private bool Read(IReadOnlyList<OwnPreset> before)
    {
        var own = new Dictionary<string, OwnPreset>(StringComparer.Ordinal);
        var problems = new HashSet<string>();
        List<string> files = [];
        try
        {
            files = Files();
        }
        catch (Exception ex) when (IsDiskProblem(ex))
        {
            Report(problems, _folder, ex);
            own = before.ToDictionary(p => p.Preset.Name, StringComparer.Ordinal);
        }

        foreach (var path in files)
        {
            var name = NameOf(path);
            try
            {
                if (EqualiserPresetName.IsListEntry(name)) throw new InvalidDataException("The preset list has an entry of its own with this name.");
                if (!own.TryAdd(name, new OwnPreset(new EqualiserPreset(name, EqualiserPresetFile.Read(path)), path))) throw new InvalidDataException("Another file has the same name.");
            }
            catch (Exception ex) when (IsDiskProblem(ex))
            {
                Report(problems, path, ex);
                var isGone = ex is InvalidDataException or FileNotFoundException or DirectoryNotFoundException;
                if (!isGone && before.FirstOrDefault(p => p.Path == path) is { } old) own.TryAdd(name, old);
            }
        }

        _reported = problems;
        var presets = new Presets([.. own.Values]);
        if (presets.Own.SequenceEqual(_presets.Own)) return false;
        _presets = presets;
        return true;
    }

    /// <summary>
    /// Saves <paramref name="curve"/> as one of the user's own presets. An old one stays whole until the new one takes
    /// its place, whatever happens meanwhile. For a new name an empty file is there first, for a moment. A crash can
    /// leave it; it holds no preset, and saving under that name again asks to replace it.
    /// </summary>
    /// <param name="name">A name that <see cref="EqualiserPresetName"/> allows.</param>
    /// <param name="replace">
    /// Whether to replace the user's preset with this name. One whose name differs only in capitals counts, as on
    /// Windows and macOS it is the same file, and keeps its name; so does a file that holds no preset.
    /// </param>
    /// <returns>Whether it was saved, and the name it has, or that of the one that was not replaced.</returns>
    /// <exception cref="IOException">It could not be written; nothing has changed.</exception>
    /// <exception cref="UnauthorizedAccessException">Likewise.</exception>
    public (bool IsSaved, string Name) Save(string name, EqualiserCurve curve, bool replace = false)
    {
        ArgumentNullException.ThrowIfNull(curve);
        name = EqualiserPresetName.Tidy(name);
        if (EqualiserPresetName.Check(name) is not PresetNameProblem.None and var problem) throw new ArgumentException($"A preset can't have this name: {problem}.", nameof(name));
        bool hasChanged;
        lock (_disk)
        {
            Directory.CreateDirectory(_folder);
            var old = FileToReplace(name);
            if (old is not null && !replace) return (false, NameOf(old));
            var path = old ?? Path.Combine(_folder, name + EqualiserPresetFile.Extension);
            Write(EqualiserPresetFile.Write(curve), path, replace: old is not null);
            if (old is not null) name = NameOf(old);
            hasChanged = Read([.. _presets.Own.Where(p => p.Path != path && p.Preset.Name != name), new OwnPreset(new EqualiserPreset(name, curve), path)]);
        }

        if (hasChanged) Changed?.Invoke(this, EventArgs.Empty);
        return (true, name);
    }

    /// <summary>Deletes the file of the user's own preset with exactly this name, if there is one.</summary>
    /// <exception cref="IOException">It could not be deleted.</exception>
    /// <exception cref="UnauthorizedAccessException">Likewise.</exception>
    public void Delete(string name)
    {
        bool hasChanged;
        lock (_disk)
        {
            var own = _presets.Own.FirstOrDefault(p => p.Preset.Name == name);
            if (own is not null && Directory.Exists(_folder)) File.Delete(own.Path);
            hasChanged = Read([.. _presets.Own.Where(p => p != own)]);
        }

        if (hasChanged) Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Writes a new file and then moves it into place, so that no preset is ever half written. A move alone can't tell
    /// whether the name is still free: on Linux and macOS it replaces a file that has come there meanwhile, even when
    /// told not to. So a new name is taken with an empty file first, which only one program can do.
    /// </summary>
    private void Write(string text, string path, bool replace)
    {
        var temporary = Path.Combine(_folder, $".{Guid.NewGuid():N}.tmp");
        var isTaken = false;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(Encoding.UTF8.GetBytes(text));
                stream.Flush(flushToDisk: true);
            }

            if (!replace)
            {
                new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None).Dispose(); // fails when a file is there
                isTaken = true;
            }

            MoveIntoPlace(temporary, path);
        }
        catch
        {
            TryDelete(temporary);
            if (isTaken) TryDeleteEmpty(path);
            throw;
        }
    }

    /// <summary>Deletes the file that took a name, but not what another program has put in its place.</summary>
    private static void TryDeleteEmpty(string path)
    {
        if (new FileInfo(path) is { Exists: true, Length: 0 }) TryDelete(path);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (IsDiskProblem(ex))
        {
            // What went wrong before is what the user is told.
        }
    }

    /// <summary>
    /// The file that has this name, or else one whose name differs only in capitals. Of several, the one whose preset
    /// is in the list.
    /// </summary>
    private string? FileToReplace(string name) => Files()
        .Where(path => NameOf(path).Equals(name, StringComparison.OrdinalIgnoreCase))
        .OrderByDescending(path => NameOf(path) == name)
        .ThenByDescending(path => _presets.Own.Any(p => p.Path == path))
        .FirstOrDefault();

    /// <summary>The preset files, always in the same order. Those that begin with a dot are the system's, such as macOS's companions of copied files.</summary>
    private List<string> Files() =>
        Directory.Exists(_folder) ? [.. ListFolder(_folder).Where(path => Path.GetFileName(path)[0] != '.').Order(StringComparer.Ordinal)] : [];

    private static string NameOf(string path) => EqualiserPresetName.Tidy(Path.GetFileNameWithoutExtension(path));

    private void Report(HashSet<string> problems, string path, Exception problem)
    {
        var key = $"{path}\n{problem.Message}";
        if (problems.Add(key) && !_reported.Contains(key)) LogNotRead(_logger, path, problem.Message);
    }

    private static bool IsDiskProblem(Exception ex) => ex is IOException or UnauthorizedAccessException or InvalidDataException;

    /// <summary>A preset of the user's, and the file it was read from: another file can have the same name in another form.</summary>
    private sealed record OwnPreset(EqualiserPreset Preset, string Path);

    /// <summary>One state of the store, replaced as a whole.</summary>
    private sealed class Presets(IReadOnlyList<OwnPreset> own)
    {
        public IReadOnlyList<OwnPreset> Own { get; } = own;

        public IReadOnlyList<EqualiserPreset> All { get; } =
        [
            .. EqualiserPresets.BuiltIn.Where(p => own.All(o => o.Preset.Name != p.Name)).Concat(own.Select(o => o.Preset))
                .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(p => p.Name, StringComparer.Ordinal),
        ];
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "No equaliser preset was read from {Path}: {Reason}")]
    private static partial void LogNotRead(ILogger logger, string path, string reason);
}
