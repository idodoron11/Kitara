namespace Kitara.Library.Storage;

/// <summary>
/// The Library's lock: <c>library.lock</c> in its folder, opened for exclusive use and held for
/// as long as the Library is open (for Kitara, the process lifetime). The OS releases it when the
/// process ends, even after a crash, so a stale file never locks a user out.
/// </summary>
/// <remarks>
/// Windows: a sharing violation on open. macOS and Linux: .NET takes an advisory <c>flock</c>
/// for <see cref="FileShare.None"/>, which every Kitara honours. The file is left in place on
/// close (deleting it would race a second Kitara opening it).
/// </remarks>
internal static class LibraryLock
{
    /// <summary>The lock file in the Library folder.</summary>
    public const string FileName = "library.lock";

    // Windows ERROR_SHARING_VIOLATION and ERROR_LOCK_VIOLATION; Unix EWOULDBLOCK (Linux 11, macOS 35).
    private const int SharingViolation = 32;
    private const int LockViolation = 33;
    private const int WouldBlockLinux = 11;
    private const int WouldBlockMacOS = 35;

    /// <summary>Takes the lock, or throws <see cref="LibraryOpenException"/> (<see cref="LibraryOpenFailure.InUse"/>) when another process holds it.</summary>
    public static FileStream Acquire(string folder)
    {
        try
        {
            return new FileStream(Path.Combine(folder, FileName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException ex) when (IsHeldElsewhere(ex))
        {
            throw new LibraryOpenException(
                LibraryOpenFailure.InUse,
                folder,
                $"The library in {folder} is in use by another Kitara.",
                ex);
        }
    }

    private static bool IsHeldElsewhere(IOException ex)
    {
        if (ex.GetType() != typeof(IOException)) return false; // not found, path too long, ...
        if (OperatingSystem.IsWindows())
        {
            var code = ex.HResult & 0xFFFF;
            return code is SharingViolation or LockViolation;
        }

        return ex.HResult == (OperatingSystem.IsMacOS() ? WouldBlockMacOS : WouldBlockLinux);
    }
}
