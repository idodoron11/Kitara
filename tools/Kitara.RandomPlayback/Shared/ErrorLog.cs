using Microsoft.Extensions.Logging;

namespace Kitara.RandomPlayback;

/// <summary>Keeps the first unexpected exception that Kitara logged: it logs those and goes on.</summary>
/// <param name="note">Told all warnings and errors that have none.</param>
internal sealed class ErrorLog(Action<string>? note)
{
    private readonly Action<string>? _note = note;
    private string? _first;

    public string? First => Volatile.Read(ref _first);

    public void Forget() => Volatile.Write(ref _first, null);

    public ILogger<T> For<T>() => new Logger<T>(this);

    private sealed class Logger<T>(ErrorLog log) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= (log._note is null ? LogLevel.Error : LogLevel.Warning);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (exception is not null) Interlocked.CompareExchange(ref log._first, $"{formatter(state, exception)}: {exception}", null);
            else if (IsEnabled(logLevel)) log._note?.Invoke(formatter(state, exception));
        }
    }
}
