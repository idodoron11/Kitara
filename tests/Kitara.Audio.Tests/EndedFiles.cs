using Microsoft.Extensions.Logging;

namespace Kitara.Audio.Tests;

/// <summary>
/// Which files have ended, for a test that follows files in real time: one that is over before the next is prepared has an end of its
/// own, however late that is heard. The event doesn't say whose it is, but the engine logs the path just before it, on the same thread.
/// </summary>
internal sealed class EndedFiles : ILogger<AudioEngine>
{
    private readonly ThreadLocal<string?> _logged = new();
    private readonly List<string> _paths = [];

    /// <summary>In the order in which <see cref="AudioEngine.Ended"/> was raised; "?" for an end that no path was logged for.</summary>
    public string[] Paths
    {
        get { lock (_paths) return [.. _paths]; }
    }

    public void Listen(AudioEngine engine) => engine.Ended += (_, _) =>
    {
        lock (_paths) _paths.Add(_logged.Value ?? "?");
    };

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        _logged.Value = eventId.Name == "LogEnded" && state is IReadOnlyList<KeyValuePair<string, object?>> values
            ? values.FirstOrDefault(value => value.Key == "Path").Value as string
            : null; // other lines have a path too
    }
}
