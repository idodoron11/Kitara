namespace Kitara.Library;

/// <summary>Why a <b>Library</b> could not be opened.</summary>
public enum LibraryOpenFailure
{
    /// <summary>Another process (another Kitara) holds the Library's lock.</summary>
    InUse,

    /// <summary>
    /// Anything else: the folder cannot be created or written, or the database cannot be read.
    /// The message says what, and the inner exception carries the cause.
    /// </summary>
    Unavailable,
}

/// <summary>The typed error <c>SqliteLibrary.Open</c> throws when it cannot open a <b>Library</b>.</summary>
public sealed class LibraryOpenException : Exception
{
    public LibraryOpenException(LibraryOpenFailure failure, string folder, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Failure = failure;
        Folder = folder;
    }

    /// <summary>Why the open failed.</summary>
    public LibraryOpenFailure Failure { get; }

    /// <summary>The Library folder that was asked for.</summary>
    public string Folder { get; }
}
