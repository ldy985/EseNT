using EseNT.Core.Enums;
using EseNT.Core.Log;
using Microsoft.Extensions.Logging;

namespace EseNT.Core.Diagnostics.Internal;

/// <summary>
/// The library's log messages, source generated. Trace: one message per unit read (page, log sector, long value), named
/// after the path taken. Debug: a choice the reader made. Information and Warning: something about the files the caller
/// may want to know (a corrected page, a header copy that was not used). Keys and row contents are never logged.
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

    [LoggerMessage(EventId = 111, EventName = "PageCorrectedOnRead", Level = LogLevel.Trace, Message = "page {Pgno}: single-bit error corrected on read")]
    public static partial void PageCorrectedOnRead(this ILogger logger, uint pgno);

    [LoggerMessage(EventId = 112, EventName = "PageChecksumNotCorrectable", Level = LogLevel.Trace, Message = "page {Pgno}: checksum bad, not correctable")]
    public static partial void PageChecksumNotCorrectable(this ILogger logger, uint pgno);

    [LoggerMessage(EventId = 113, EventName = "PageChecksumBad", Level = LogLevel.Trace, Message = "page {Pgno}: checksum bad")]
    public static partial void PageChecksumBad(this ILogger logger, uint pgno);

    [LoggerMessage(EventId = 114, EventName = "PageObjidMismatch", Level = LogLevel.Trace, Message = "page {Pgno}: objidFDP {Objid}, expected {ExpectedObjid}")]
    public static partial void PageObjidMismatch(this ILogger logger, uint pgno, uint objid, uint expectedObjid);

    [LoggerMessage(EventId = 115, EventName = "PageFromOverlay", Level = LogLevel.Trace, Message = "page {Pgno} read from the replay overlay")]
    public static partial void PageFromOverlay(this ILogger logger, uint pgno);

    [LoggerMessage(EventId = 116, EventName = "PageUninitialized", Level = LogLevel.Trace, Message = "page {Pgno} is uninitialized (all zero)")]
    public static partial void PageUninitialized(this ILogger logger, uint pgno);

    [LoggerMessage(EventId = 117, EventName = "PageFromFile", Level = LogLevel.Trace, Message = "page {Pgno} read from the file")]
    public static partial void PageFromFile(this ILogger logger, uint pgno);

    // Long values (EseDatabase).
    [LoggerMessage(EventId = 120, EventName = "LongValueRead", Level = LogLevel.Trace, Message = "table {Table}: long value of {Size} bytes read")]
    public static partial void LongValueRead(this ILogger logger, string table, uint size);

    [LoggerMessage(EventId = 121, EventName = "LongValueStreamOpened", Level = LogLevel.Trace, Message = "table {Table}: stream over a long value of {Size} bytes opened")]
    public static partial void LongValueStreamOpened(this ILogger logger, string table, uint size);

    // Catalog (EseDatabase).
    [LoggerMessage(EventId = 130, EventName = "CatalogFromShadow", Level = LogLevel.Warning, Message = "MSysObjects could not be read; MSysObjectsShadow used")]
    public static partial void CatalogFromShadow(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 131, EventName = "CatalogCallbackIgnored", Level = LogLevel.Trace, Message = "catalog: callback record of table objid {Objid} ignored")]
    public static partial void CatalogCallbackIgnored(this ILogger logger, uint objid);

    [LoggerMessage(EventId = 132, EventName = "CatalogSlvIgnored", Level = LogLevel.Trace, Message = "catalog: obsolete SLV record of table objid {Objid} ignored")]
    public static partial void CatalogSlvIgnored(this ILogger logger, uint objid);

    [LoggerMessage(EventId = 133, EventName = "CatalogEse97Derived", Level = LogLevel.Trace, Message = "catalog: table {Table} derives from an ESE97 template (its rows are refused)")]
    public static partial void CatalogEse97Derived(this ILogger logger, string table);

    // The library boundary (EseDatabase).
    [LoggerMessage(EventId = 140, EventName = "BackstopConversion", Level = LogLevel.Error, Message = "malformed data reached an unchecked operation")]
    public static partial void BackstopConversion(this ILogger logger, Exception exception);

    // Log files (LogStream).
    [LoggerMessage(EventId = 200, EventName = "LogFileInvalidHeader", Level = LogLevel.Trace, Message = "log file {File} skipped: invalid header")]
    public static partial void LogFileInvalidHeader(this ILogger logger, Exception exception, string file);

    [LoggerMessage(EventId = 201, EventName = "LogFileOtherSet", Level = LogLevel.Trace, Message = "log file {File} (generation {Generation}) skipped: it belongs to another log set")]
    public static partial void LogFileOtherSet(this ILogger logger, string file, int generation);

    [LoggerMessage(EventId = 202, EventName = "LogGenerationHeaderOk", Level = LogLevel.Trace, Message = "log file {File}: header of generation {Generation} is valid")]
    public static partial void LogGenerationHeaderOk(this ILogger logger, string file, int generation);

    [LoggerMessage(EventId = 203, EventName = "LogGenerationRead", Level = LogLevel.Trace, Message = "log generation {Generation} read")]
    public static partial void LogGenerationRead(this ILogger logger, int generation);

    [LoggerMessage(EventId = 204, EventName = "LogSectorStale", Level = LogLevel.Trace, Message = "log generation {Generation} sector {Sector} is stale (empty)")]
    public static partial void LogSectorStale(this ILogger logger, int generation, int sector);

    [LoggerMessage(EventId = 205, EventName = "LogSectorValid", Level = LogLevel.Trace, Message = "log generation {Generation} sector {Sector} is valid")]
    public static partial void LogSectorValid(this ILogger logger, int generation, int sector);

    [LoggerMessage(EventId = 206, EventName = "LogSectorShadow", Level = LogLevel.Trace, Message = "log generation {Generation} sector {Sector} is a shadow copy (empty)")]
    public static partial void LogSectorShadow(this ILogger logger, int generation, int sector);

    [LoggerMessage(EventId = 207, EventName = "LogSectorZero", Level = LogLevel.Trace, Message = "log generation {Generation} sector {Sector} is zero (end of data)")]
    public static partial void LogSectorZero(this ILogger logger, int generation, int sector);

    [LoggerMessage(EventId = 208, EventName = "LogSectorRepaired", Level = LogLevel.Trace, Message = "log generation {Generation} sector {Sector} repaired from its shadow")]
    public static partial void LogSectorRepaired(this ILogger logger, int generation, int sector);

    [LoggerMessage(EventId = 209, EventName = "LogFragmentReassembled", Level = LogLevel.Trace, Message = "log record at {Position} put together from its fragments")]
    public static partial void LogFragmentReassembled(this ILogger logger, LgPos position);

    [LoggerMessage(EventId = 210, EventName = "LogFragmentBegin", Level = LogLevel.Trace, Message = "log record at {Position} starts with a fragment")]
    public static partial void LogFragmentBegin(this ILogger logger, LgPos position);

    [LoggerMessage(EventId = 211, EventName = "LogOpenFragmentDropped", Level = LogLevel.Trace, Message = "log record at {Position} dropped: the valid log ends inside it")]
    public static partial void LogOpenFragmentDropped(this ILogger logger, LgPos position);

    // Checkpoint files (ReplayHeader).
    [LoggerMessage(EventId = 220, EventName = "CheckpointChecksumBad", Level = LogLevel.Trace, Message = "checkpoint copy {Copy} checksum bad")]
    public static partial void CheckpointChecksumBad(this ILogger logger, int copy);

    [LoggerMessage(EventId = 221, EventName = "CheckpointWrongFileType", Level = LogLevel.Trace, Message = "checkpoint copy {Copy} filetype is not checkpoint")]
    public static partial void CheckpointWrongFileType(this ILogger logger, int copy);

    // Replay (ReplaySource, RedoEngine).
    [LoggerMessage(EventId = 300, EventName = "ReplayCheckpointOtherSet", Level = LogLevel.Trace, Message = "checkpoint {File} skipped: it belongs to another log set")]
    public static partial void ReplayCheckpointOtherSet(this ILogger logger, string file);

    [LoggerMessage(EventId = 301, EventName = "ReplayCheckpointUnusable", Level = LogLevel.Trace, Message = "checkpoint {File} skipped: unusable")]
    public static partial void ReplayCheckpointUnusable(this ILogger logger, Exception exception, string file);

    [LoggerMessage(EventId = 302, EventName = "ReplayCheckpointMissing", Level = LogLevel.Trace, Message = "no usable checkpoint: replay starts at the lowest generation {Generation}")]
    public static partial void ReplayCheckpointMissing(this ILogger logger, int generation);

    [LoggerMessage(EventId = 303, EventName = "ReplayDbidAssumed", Level = LogLevel.Trace, Message = "no attach information: dbid {Dbid} taken as this database")]
    public static partial void ReplayDbidAssumed(this ILogger logger, byte dbid);

    [LoggerMessage(EventId = 304, EventName = "ReplayOtherDatabase", Level = LogLevel.Trace, Message = "log record at {Position} skipped: it belongs to another database (dbid {Dbid})")]
    public static partial void ReplayOtherDatabase(this ILogger logger, LgPos position, byte dbid);

    [LoggerMessage(EventId = 305, EventName = "ReplayPreimageDecoded", Level = LogLevel.Trace, Message = "replay preimage decoded, flags 0x{Flags:X}")]
    public static partial void ReplayPreimageDecoded(this ILogger logger, uint flags);

    [LoggerMessage(EventId = 306, EventName = "ReplayMerge2", Level = LogLevel.Trace, Message = "replay.Merge2 type {MergeType}")]
    public static partial void ReplayMerge2(this ILogger logger, byte mergeType);

    [LoggerMessage(EventId = 307, EventName = "ReplayOpenSessionsUndone", Level = LogLevel.Debug, Message = "undoing {Entries} operation(s) of {Sessions} open session(s)")]
    public static partial void ReplayOpenSessionsUndone(this ILogger logger, int entries, int sessions);

    [LoggerMessage(EventId = 308, EventName = "ReplayUndoOtherState", Level = LogLevel.Debug, Message = "undo of {Position}: no matching node of objid {Objid} has the expected deleted state; the one found is used")]
    public static partial void ReplayUndoOtherState(this ILogger logger, LgPos position, uint objid);

    [LoggerMessage(EventId = 309, EventName = "ReplayOperationUndone", Level = LogLevel.Trace, Message = "undo of {Position} ({Kind}) on page {Pgno}, line {Line}")]
    public static partial void ReplayOperationUndone(this ILogger logger, LgPos position, LrType kind, uint pgno, int line);
}
