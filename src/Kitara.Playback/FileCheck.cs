using Kitara.Audio;

namespace Kitara.Playback;

/// <summary>
/// Finds files that are not there before the player opens them, for one pass over many
/// <b>Entries</b>. It asks for each drive or share once, so a <b>Not accessible</b> one costs one
/// wait and not one per Entry. Of a file whose disk doesn't answer in time it finds no error: the player finds out, and waits for nobody.
/// </summary>
internal sealed class FileCheck(DiskQuestions disks)
{
    private readonly Dictionary<string, bool> _roots = [];

    /// <summary>Why the file at <paramref name="path"/> cannot be opened; null when it is there, whatever it holds.</summary>
    public PlayerError? FindError(string path)
    {
        if (!IsAccessible(Path.GetPathRoot(path))) return new PlayerError(AudioError.UnreadableFile, path, "Its drive or share is not accessible.");
        return disks.Ask(path, path, () => File.Exists(path), unknown: true) ? null : new PlayerError(AudioError.UnreadableFile, path, "The file does not exist.");
    }

    private bool IsAccessible(string? root)
    {
        if (string.IsNullOrEmpty(root)) return true;
        if (!_roots.TryGetValue(root, out var accessible)) _roots[root] = accessible = disks.Ask(root, root, () => Directory.Exists(root), unknown: true);
        return accessible;
    }
}
