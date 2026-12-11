using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace EseNT.Cli;

/// <summary>
/// The tool's sink for the reader's log messages: it counts them, which gives the path counters the tool prints and writes
/// to its .stats.txt files. A message below Information is counted under its text, one at or above it under
/// "event." and its event name. One instance per command; thread safe.
/// </summary>
internal sealed class CounterLog : ILoggerFactory, ILogger
{
    private readonly ConcurrentDictionary<string, long> _counts = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<(string Name, string Message)> _events = new();

    /// <summary>The counters, sorted by name.</summary>
    public IReadOnlyList<KeyValuePair<string, long>> Counters => [.. _counts.OrderBy(kv => kv.Key, StringComparer.Ordinal)];

    /// <summary>The messages at Information and above, in order of arrival.</summary>
    public IReadOnlyCollection<(string Name, string Message)> Events => _events;

    public ILogger CreateLogger(string categoryName) => this;

    public void AddProvider(ILoggerProvider provider)
    {
    }

    public void Dispose()
    {
    }

    public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        string message = formatter(state, exception);
        if (logLevel < LogLevel.Information)
        {
            _counts.AddOrUpdate(message, 1L, static (_, v) => v + 1);
            return;
        }

        string name = eventId.Name ?? eventId.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _counts.AddOrUpdate("event." + name, 1L, static (_, v) => v + 1);
        _events.Enqueue((name, message));
    }
}
