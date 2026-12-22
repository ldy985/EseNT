using System.Collections.Concurrent;
using System.Collections.Frozen;
using Microsoft.Extensions.Logging;

namespace EseNT.Cli;

/// <summary>
/// The tool's sink for the reader's log messages: it counts them, which gives the path counters the tool prints and writes
/// to its .stats.txt files. A message below Information is counted under the counter name of its event
/// (<see cref="CounterNames"/>), one at or above it under "event." and its event name. An event without a counter name is
/// not counted, so a new message in the library does not change the tool's output. One instance per command; thread safe.
/// </summary>
internal sealed class CounterLog : ILoggerFactory, ILogger
{
    /// <summary>
    /// Event name to counter name. The names are part of the tool's output (and of the golden baseline), so they do not
    /// follow the message texts. Null: the message text itself, which carries a kind worth counting apart (a copy number,
    /// flags, a merge type).
    /// </summary>
    private static readonly FrozenDictionary<string, string?> CounterNames = new Dictionary<string, string?>(StringComparer.Ordinal)
    {
        ["PageCorrectedOnRead"] = "page.single-bit corrected",
        ["PageChecksumNotCorrectable"] = "page.checksum bad (not correctable)",
        ["PageChecksumBad"] = "page.checksum bad",
        ["PageObjidMismatch"] = "page.objidFDP mismatch",
        ["PageFromOverlay"] = "overlay page read",
        ["PageUninitialized"] = "page.uninitialized (all zero)",
        ["PageFromFile"] = "page read from file",
        ["LongValueRead"] = "LV read",
        ["LongValueStreamOpened"] = "LV stream opened",
        ["CatalogCallbackIgnored"] = "catalog.callback record (ignored)",
        ["CatalogSlvIgnored"] = "catalog.obsolete SLV record (ignored)",
        ["CatalogEse97Derived"] = "catalog.derived table of an ESE97 template (rows refused)",
        ["LogFileInvalidHeader"] = "log.file with invalid header skipped",
        ["LogFileOtherSet"] = "log.file of another log set skipped",
        ["LogGenerationHeaderOk"] = "log.generation header ok",
        ["LogGenerationRead"] = "log.generation read",
        ["LogSectorStale"] = "log.sector stale (empty)",
        ["LogSectorValid"] = "log.sector valid",
        ["LogSectorShadow"] = "log.sector shadow (empty)",
        ["LogSectorZero"] = "log.sector zero (end of data)",
        ["LogSectorRepaired"] = "log.sector repaired from shadow",
        ["LogFragmentReassembled"] = "log.fragmented record reassembled",
        ["LogFragmentBegin"] = "log.FragmentBegin",
        ["LogOpenFragmentDropped"] = "log.open fragment at end of valid run (dropped)",
        ["CheckpointChecksumBad"] = null,
        ["CheckpointWrongFileType"] = null,
        ["ReplayCheckpointOtherSet"] = "replay.checkpoint of another log set skipped",
        ["ReplayCheckpointUnusable"] = "replay.unusable checkpoint skipped",
        ["ReplayCheckpointMissing"] = "replay.checkpoint missing: start at lowest generation",
        ["ReplayDbidAssumed"] = "replay.dbid assumed (no attach information)",
        ["ReplayOtherDatabase"] = "replay.record of another database skipped",
        ["ReplayPreimageDecoded"] = null,
        ["ReplayMerge2"] = null,
    }.ToFrozenDictionary(StringComparer.Ordinal);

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
        string name = eventId.Name ?? eventId.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (logLevel < LogLevel.Information)
        {
            if (CounterNames.TryGetValue(name, out string? counter))
            {
                _counts.AddOrUpdate(counter ?? formatter(state, exception), 1L, static (_, v) => v + 1);
            }

            return;
        }

        _counts.AddOrUpdate("event." + name, 1L, static (_, v) => v + 1);
        _events.Enqueue((name, exception is null ? formatter(state, exception) : $"{formatter(state, exception)}: {exception.Message}"));
    }
}
