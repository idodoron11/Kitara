using System.Globalization;
using Avalonia.Threading;
using Kitara.App.Features.TrackList;
using Kitara.Library;

namespace Kitara.App.Features.Scanning;

/// <summary>
/// Runs the <b>Scans</b> the owner starts (one at a time, in order) and shows them in the message
/// bar: "Scanning n of m" with Cancel while one runs, then what it did. Progress arrives on the
/// scanning thread and is shown through <see cref="Dispatcher.UIThread"/>, the newest only.
/// UI-thread-only; disposed by its creator.
/// </summary>
public sealed class LibraryScanner : IMusicScans, IDisposable
{
    private readonly ILibrary library;
    private readonly IScanMessages message;
    private CancellationTokenSource cancel = new();
    private Task queue = Task.CompletedTask;
    private int running;
    private bool cancelling; // until the Scans running when Cancel was pressed have stopped
    private ScanProgress? latest; // written on the scanning thread, read on the UI thread
    private int progressPosted;
    private bool disposed;

    public LibraryScanner(ILibrary library, IScanMessages message)
    {
        this.library = library;
        this.message = message;
        library.ScanProgressed += OnScanProgressed;
    }

    /// <summary>Scans the folders (recursively) and files into the Library after any Scan already queued.</summary>
    /// <returns>The Scan's summary; null when the scanner was disposed first.</returns>
    public async Task<ScanSummary?> ScanAsync(IReadOnlyList<string> paths)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var token = cancel.Token;
        var previous = queue;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        queue = done.Task;
        running++;
        try
        {
            await previous;
            if (disposed) return null;
            return Show(await library.ScanAsync(paths, token));
        }
        catch (ObjectDisposedException) when (disposed)
        {
            return null; // the Library closed under a running Scan: nothing is shown any more
        }
        finally
        {
            if (--running == 0) cancelling = false;
            done.SetResult();
        }
    }

    /// <summary>Cancels the running Scan and any queued after it; the next Scan started runs normally.</summary>
    public void Cancel()
    {
        cancelling = true;
        cancel.Cancel();
        cancel.Dispose();
        cancel = new CancellationTokenSource();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        library.ScanProgressed -= OnScanProgressed;
        cancel.Cancel();
        cancel.Dispose();
    }

    /// <summary>The summary's text: "n tracks added", the unreadable count when there is one, and whether it was cancelled.</summary>
    public static string Describe(ScanSummary summary)
    {
        var text = Count(summary.Added, "track") + " added";
        if (summary.Unreadable > 0) text += ", " + Count(summary.Unreadable, "file") + " could not be read";
        return summary.Cancelled ? "Scan cancelled: " + text : text;
    }

    private static string Count(int count, string noun) =>
        string.Create(CultureInfo.CurrentCulture, $"{count:N0} {noun}{(count == 1 ? "" : "s")}");

    private ScanSummary Show(ScanSummary summary)
    {
        if (!disposed && running == 1) message.ShowNote(Describe(summary)); // a queued Scan shows its own progress next
        return summary;
    }

    // Raised on the scanning thread, after every file: keep the newest, post at most one update at a time.
    private void OnScanProgressed(object? sender, ScanProgress progress)
    {
        Volatile.Write(ref latest, progress);
        if (Interlocked.Exchange(ref progressPosted, 1) == 0) Dispatcher.UIThread.Post(ShowProgress);
    }

    private void ShowProgress()
    {
        Volatile.Write(ref progressPosted, 0);
        var progress = Volatile.Read(ref latest);
        if (disposed || progress is null || running == 0 || cancelling) return;
        message.ShowProgress(
            string.Create(CultureInfo.CurrentCulture, $"Scanning {progress.Scanned:N0} of {progress.Total:N0}"),
            Cancel);
    }
}
