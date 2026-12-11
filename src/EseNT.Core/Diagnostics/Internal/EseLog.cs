using Microsoft.Extensions.Logging;

namespace EseNT.Core.Diagnostics.Internal;

/// <summary>
/// The library's log messages, source generated. Trace: one message per unit read (page, log sector, long value), named
/// after the path taken. Debug: a choice the reader made. Information and Warning: something about the files the caller
/// may want to know (a corrected page, a header copy that was not used).
/// </summary>
internal static partial class EseLog
{
    // Database header (EseDatabase).
    [LoggerMessage(EventId = 100, EventName = "HeaderShadowUsed", Level = LogLevel.Warning, Message = "primary database header invalid; shadow header copy used")]
    public static partial void HeaderShadowUsed(this ILogger logger);

    [LoggerMessage(EventId = 101, EventName = "HeaderCopiesDiffer", Level = LogLevel.Warning, Message = "both database header copies are valid but differ; primary used")]
    public static partial void HeaderCopiesDiffer(this ILogger logger);

    // Pages (EseDatabase).
    [LoggerMessage(EventId = 110, EventName = "PageBitCorrected", Level = LogLevel.Warning, Message = "page {Pgno}: {Count} single-bit error(s) corrected in memory, first at bit {Bit}")]
    public static partial void PageBitCorrected(this ILogger logger, uint pgno, int count, int bit);

    [LoggerMessage(EventId = 111, EventName = "PageCorrectedOnRead", Level = LogLevel.Trace, Message = "page.single-bit corrected")]
    public static partial void PageCorrectedOnRead(this ILogger logger);

    [LoggerMessage(EventId = 112, EventName = "PageChecksumNotCorrectable", Level = LogLevel.Trace, Message = "page.checksum bad (not correctable)")]
    public static partial void PageChecksumNotCorrectable(this ILogger logger);

    [LoggerMessage(EventId = 113, EventName = "PageChecksumBad", Level = LogLevel.Trace, Message = "page.checksum bad")]
    public static partial void PageChecksumBad(this ILogger logger);

    [LoggerMessage(EventId = 114, EventName = "PageObjidMismatch", Level = LogLevel.Trace, Message = "page.objidFDP mismatch")]
    public static partial void PageObjidMismatch(this ILogger logger);

    [LoggerMessage(EventId = 115, EventName = "PageFromOverlay", Level = LogLevel.Trace, Message = "overlay page read")]
    public static partial void PageFromOverlay(this ILogger logger);

    [LoggerMessage(EventId = 116, EventName = "PageUninitialized", Level = LogLevel.Trace, Message = "page.uninitialized (all zero)")]
    public static partial void PageUninitialized(this ILogger logger);

    [LoggerMessage(EventId = 117, EventName = "PageFromFile", Level = LogLevel.Trace, Message = "page read from file")]
    public static partial void PageFromFile(this ILogger logger);

    // Long values (EseDatabase).
    [LoggerMessage(EventId = 120, EventName = "LongValueRead", Level = LogLevel.Trace, Message = "LV read")]
    public static partial void LongValueRead(this ILogger logger);

    [LoggerMessage(EventId = 121, EventName = "LongValueStreamOpened", Level = LogLevel.Trace, Message = "LV stream opened")]
    public static partial void LongValueStreamOpened(this ILogger logger);

    // Catalog (EseDatabase).
    [LoggerMessage(EventId = 130, EventName = "CatalogFromShadow", Level = LogLevel.Warning, Message = "{Message}")]
    public static partial void CatalogFromShadow(this ILogger logger, string message);

    [LoggerMessage(EventId = 131, EventName = "CatalogCallbackIgnored", Level = LogLevel.Trace, Message = "catalog.callback record (ignored)")]
    public static partial void CatalogCallbackIgnored(this ILogger logger);

    [LoggerMessage(EventId = 132, EventName = "CatalogSlvIgnored", Level = LogLevel.Trace, Message = "catalog.obsolete SLV record (ignored)")]
    public static partial void CatalogSlvIgnored(this ILogger logger);

    [LoggerMessage(EventId = 133, EventName = "CatalogEse97Derived", Level = LogLevel.Trace, Message = "catalog.derived table of an ESE97 template (rows refused)")]
    public static partial void CatalogEse97Derived(this ILogger logger);

    // The library boundary (EseDatabase).
    [LoggerMessage(EventId = 140, EventName = "BackstopConversion", Level = LogLevel.Error, Message = "{Message}")]
    public static partial void BackstopConversion(this ILogger logger, string message, Exception exception);

    // Log files (LogStream).
    [LoggerMessage(EventId = 200, EventName = "LogFileInvalidHeader", Level = LogLevel.Trace, Message = "log.file with invalid header skipped")]
    public static partial void LogFileInvalidHeader(this ILogger logger);

    [LoggerMessage(EventId = 201, EventName = "LogFileOtherSet", Level = LogLevel.Trace, Message = "log.file of another log set skipped")]
    public static partial void LogFileOtherSet(this ILogger logger);

    [LoggerMessage(EventId = 202, EventName = "LogGenerationHeaderOk", Level = LogLevel.Trace, Message = "log.generation header ok")]
    public static partial void LogGenerationHeaderOk(this ILogger logger);

    [LoggerMessage(EventId = 203, EventName = "LogGenerationRead", Level = LogLevel.Trace, Message = "log.generation read")]
    public static partial void LogGenerationRead(this ILogger logger);

    [LoggerMessage(EventId = 204, EventName = "LogSectorStale", Level = LogLevel.Trace, Message = "log.sector stale (empty)")]
    public static partial void LogSectorStale(this ILogger logger);

    [LoggerMessage(EventId = 205, EventName = "LogSectorValid", Level = LogLevel.Trace, Message = "log.sector valid")]
    public static partial void LogSectorValid(this ILogger logger);

    [LoggerMessage(EventId = 206, EventName = "LogSectorShadow", Level = LogLevel.Trace, Message = "log.sector shadow (empty)")]
    public static partial void LogSectorShadow(this ILogger logger);

    [LoggerMessage(EventId = 207, EventName = "LogSectorZero", Level = LogLevel.Trace, Message = "log.sector zero (end of data)")]
    public static partial void LogSectorZero(this ILogger logger);

    [LoggerMessage(EventId = 208, EventName = "LogSectorRepaired", Level = LogLevel.Trace, Message = "log.sector repaired from shadow")]
    public static partial void LogSectorRepaired(this ILogger logger);

    [LoggerMessage(EventId = 209, EventName = "LogFragmentReassembled", Level = LogLevel.Trace, Message = "log.fragmented record reassembled")]
    public static partial void LogFragmentReassembled(this ILogger logger);

    [LoggerMessage(EventId = 210, EventName = "LogFragmentBegin", Level = LogLevel.Trace, Message = "log.FragmentBegin")]
    public static partial void LogFragmentBegin(this ILogger logger);

    [LoggerMessage(EventId = 211, EventName = "LogOpenFragmentDropped", Level = LogLevel.Trace, Message = "log.open fragment at end of valid run (dropped)")]
    public static partial void LogOpenFragmentDropped(this ILogger logger);

    // Checkpoint files (LogStream).
    [LoggerMessage(EventId = 220, EventName = "CheckpointChecksumBad", Level = LogLevel.Trace, Message = "checkpoint copy {Copy} checksum bad")]
    public static partial void CheckpointChecksumBad(this ILogger logger, int copy);

    [LoggerMessage(EventId = 221, EventName = "CheckpointWrongFileType", Level = LogLevel.Trace, Message = "checkpoint copy {Copy} filetype is not checkpoint")]
    public static partial void CheckpointWrongFileType(this ILogger logger, int copy);

    // Replay (RedoEngine).
    [LoggerMessage(EventId = 300, EventName = "ReplayCheckpointOtherSet", Level = LogLevel.Trace, Message = "replay.checkpoint of another log set skipped")]
    public static partial void ReplayCheckpointOtherSet(this ILogger logger);

    [LoggerMessage(EventId = 301, EventName = "ReplayCheckpointUnusable", Level = LogLevel.Trace, Message = "replay.unusable checkpoint skipped")]
    public static partial void ReplayCheckpointUnusable(this ILogger logger);

    [LoggerMessage(EventId = 302, EventName = "ReplayCheckpointMissing", Level = LogLevel.Trace, Message = "replay.checkpoint missing: start at lowest generation")]
    public static partial void ReplayCheckpointMissing(this ILogger logger);

    [LoggerMessage(EventId = 303, EventName = "ReplayDbidAssumed", Level = LogLevel.Trace, Message = "replay.dbid assumed (no attach information)")]
    public static partial void ReplayDbidAssumed(this ILogger logger);

    [LoggerMessage(EventId = 304, EventName = "ReplayOtherDatabase", Level = LogLevel.Trace, Message = "replay.record of another database skipped")]
    public static partial void ReplayOtherDatabase(this ILogger logger);

    [LoggerMessage(EventId = 305, EventName = "ReplayPreimageDecoded", Level = LogLevel.Trace, Message = "replay preimage decoded, flags 0x{Flags:X}")]
    public static partial void ReplayPreimageDecoded(this ILogger logger, uint flags);

    [LoggerMessage(EventId = 306, EventName = "ReplayMerge2", Level = LogLevel.Trace, Message = "replay.Merge2 type {MergeType}")]
    public static partial void ReplayMerge2(this ILogger logger, byte mergeType);
}
