using Microsoft.Extensions.Logging;

namespace Kitara.Audio.Tests;

/// <summary>Holds up the count of each file's exact length where it starts, until that file is released.</summary>
internal sealed class CountHoldingLogger(string[] paths) : ILogger<AudioEngine>
{
    private readonly Dictionary<string, ManualResetEventSlim> _released = paths.ToDictionary(path => path, _ => new ManualResetEventSlim());
    private readonly CountdownEvent _held = new(paths.Length);

    /// <summary>A count was done to its end, not called off.</summary>
    public bool HasCounted { get; private set; }

    public void WaitUntilAllAreHeld() =>
        Assert.True(_held.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken), "a count never started");

    public void Release(string path) => _released[path].Set();

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        var message = formatter(state, exception);
        if (message.StartsWith("Counted the exact length", StringComparison.Ordinal)) HasCounted = true;
        if (!message.StartsWith("Counting the exact length", StringComparison.Ordinal)) return;
        _held.Signal();
        _released.Single(file => message.EndsWith(file.Key, StringComparison.Ordinal)).Value.Wait(TimeSpan.FromSeconds(30));
    }
}
