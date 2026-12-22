using EseNT.Core.Diagnostics;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace EseNT.Core;

/// <summary>
/// Options for opening a database. The defaults are the strict ones: the reader behaves like an engine that is
/// not allowed to repair anything. Every deviation from the defaults is reported through <see cref="EseDiagnostics"/>.
/// </summary>
public sealed record EseOpenOptions
{
    /// <summary>
    /// When true, a page whose checksum fails is checked against the ECC the engine stores in every page; if exactly the
    /// kind of damage the engine repairs (one flipped bit per checksum block, cpage.cxx ErrValidatePage ->
    /// checksumu.cxx TryFixPage) is found, the bit is corrected IN MEMORY (the file is never written) and the correction is
    /// reported (<see cref="EseDiagnostics.CorrectedPages"/>, and logged as a warning). Default false: any checksum failure is an
    /// <see cref="EseCorruptException"/>.
    /// </summary>
    public bool CorrectSingleBitErrors { get; init; }

    /// <summary>Diagnostic: a replay error stops the replay and is kept in ReplayStats.Error instead of failing the open.</summary>
    internal bool ReplayStopOnError { get; init; }

    /// <summary>Diagnostic: replay only the records before this log position.</summary>
    internal Log.LgPos? ReplayStopAt { get; init; }

    /// <summary>What to do with a database that was not shut down cleanly. Default: <see cref="EseRecoveryMode.Replay"/>.</summary>
    public EseRecoveryMode Recovery { get; init; } = EseRecoveryMode.Replay;

    /// <summary>
    /// When true and the primary catalog (MSysObjects, pgno 4) cannot be read, the shadow catalog (MSysObjectsShadow,
    /// pgno 24) is read instead and <see cref="EseDiagnostics.CatalogFromShadow"/> is set. The engine never does this
    /// in a normal attach (only repair does, repair.cxx), so the default is false: the primary failure is the error.
    /// </summary>
    public bool AllowShadowCatalogFallback { get; init; }

    /// <summary>Upper bound of the verified-page cache in bytes (default 64 MiB). 0 disables the cache.</summary>
    public long PageCacheBytes { get; init; } = 64L * 1024 * 1024;

    /// <summary>
    /// Where the readers of the database, its log files and the replay get their loggers; the default logs nothing. Messages
    /// are written on the thread that reads, possibly from several threads at once. Warning: something about the files (a
    /// page corrected, a header copy not used); Debug: a choice the replay made; Trace: one message per page, log sector or
    /// long value read. Keys and row contents are never logged.
    /// </summary>
    public ILoggerFactory LoggerFactory
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    } = NullLoggerFactory.Instance;

    /// <summary>Default options (strict).</summary>
    public static EseOpenOptions Default { get; } = new();
}