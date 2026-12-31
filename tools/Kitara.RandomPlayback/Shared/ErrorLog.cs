using Microsoft.Extensions.Logging;

namespace Kitara.RandomPlayback;

/// <summary>Keeps the first unexpected exception that Kitara logged: it logs those and goes on.</summary>
internal sealed class ErrorLog
{
    private string? _first;

    public string? First => Volatile.Read(ref _first);

    public ILogger<T> For<T>() => new Logger<T>(this);

    private sealed class Logger<T>(ErrorLog log) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (exception is not null) Interlocked.CompareExchange(ref log._first, $"{formatter(state, exception)}: {exception}", null);
        }
    }
}
