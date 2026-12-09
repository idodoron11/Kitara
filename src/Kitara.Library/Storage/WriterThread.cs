using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;

namespace Kitara.Library.Storage;

/// <summary>
/// The Library's one writer (SQLite access layer): a dedicated thread that owns the write connection
/// and runs queued work in order. Readers use their own connections and are never blocked (WAL).
/// </summary>
internal sealed class WriterThread : IDisposable
{
    private readonly BlockingCollection<Action> queue = [];
    private readonly SqliteConnection connection;
    private readonly Thread thread;

    public WriterThread(SqliteConnection connection)
    {
        this.connection = connection;
        thread = new Thread(Loop) { IsBackground = true, Name = "kitara-library" };
        thread.Start();
    }

    /// <summary>Runs <paramref name="work"/> on the writer thread with the write connection.</summary>
    /// <exception cref="ObjectDisposedException">The writer has been disposed.</exception>
    public Task<T> RunAsync<T>(Func<SqliteConnection, T> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Run()
        {
            try
            {
                done.SetResult(work(connection));
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        }

        try
        {
            queue.Add(Run);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            throw new ObjectDisposedException(nameof(WriterThread), "The Library is closed.");
        }

        return done.Task;
    }

    /// <summary>Finishes the queued work, then closes the write connection.</summary>
    public void Dispose()
    {
        queue.CompleteAdding();
        thread.Join();
        queue.Dispose();
        connection.Dispose();
    }

    private void Loop()
    {
        foreach (var work in queue.GetConsumingEnumerable())
        {
            work();
        }
    }
}
