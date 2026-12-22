using EseNT.Core.BTree;
using EseNT.Core.Diagnostics;
using EseNT.Core.Diagnostics.Internal;
using EseNT.Core.Enums;
using EseNT.Core.Headers;
using EseNT.Core.Redo.Internal;
using EseNT.Core.Schema;
using EseNT.Core.Schema.Internal;
using EseNT.Core.Storage;
using EseNT.Core.Storage.Internal;
using EseNT.Core.Values;
using Microsoft.Extensions.Logging;

namespace EseNT.Core;

/// <summary>
/// A read-only ESE (Windows Extensible Storage Engine) database file. Clean (dbstate 3) and dirty-shutdown (dbstate 2)
/// files are both supported; a dirty file is replayed in memory (see <see cref="Open(EseContext, EseOpenOptions?)"/>).
/// Format knowledge comes only from the spec documents under docs\spec\ (see docs\SPEC_GAPS.md).
/// <para>
/// Thread-safety contract: after a successful open, any number of threads may call <see cref="ReadRows(TableDef)"/>,
/// <see cref="TryFindTable"/>, <see cref="VerifyAllPages"/> and read the metadata properties concurrently (the page cache and
/// the diagnostics are internally synchronized; returned <see cref="Row"/> values are not shared). One enumeration (and one
/// <see cref="BTreeCursor"/>) must be used by one thread at a time. <see cref="Dispose"/> must not run concurrently with
/// reads. The file must not be modified by another process while it is open (the length is read once at open and pages are
/// cached).
/// </para>
/// </summary>
public sealed partial class EseDatabase : IDisposable
{
    private readonly EseContext _context;
    private readonly bool _ownsContext;
    private readonly EseFile _file;
    private readonly List<TableDef> _tables;
    private readonly PageCache _cache;
    private readonly long _length;
    private readonly object _overlayLock = new();
    private volatile bool _disposed;

    private EseDatabase(EseContext context, bool ownsContext, DatabaseHeader header, ShadowedHeaderStatus headerStatus, bool headerCopiesDiffer, EseOpenOptions options)
    {
        _context = context;
        _ownsContext = ownsContext;
        _file = context.Database;
        Header = header;
        Options = options;
        LoggerFactory = options.LoggerFactory;
        Logger = LoggerFactory.CreateLogger<EseDatabase>();
        Diagnostics = new EseDiagnostics(Logger);
        _tables = new List<TableDef>();
        _length = _file.Length;
        CbPage = (int)header.PageSize; // one of 2048..32768: the header election accepted no other value
        _cache = new PageCache(options.PageCacheBytes, CbPage);
        PageCountBound = Math.Max(1, _length / CbPage);
        HeaderStatus = headerStatus;
        if (headerStatus == ShadowedHeaderStatus.PrimaryBad)
        {
            Logger.HeaderShadowUsed();
        }
        else if (headerCopiesDiffer)
        {
            Logger.HeaderCopiesDiffer();
        }
    }

    /// <summary>Validated database header (dbheader.md).</summary>
    public DatabaseHeader Header { get; }

    /// <summary>Which of the two header copies were valid when the header was read (dbheader.md 4.2).</summary>
    public ShadowedHeaderStatus HeaderStatus { get; }

    /// <summary>Options this database was opened with.</summary>
    public EseOpenOptions Options { get; }

    /// <summary>Per-database diagnostics (corrections, shadow use, backstop conversions).</summary>
    public EseDiagnostics Diagnostics { get; }

    /// <summary>The factory the readers of this database's files take their loggers from (<see cref="EseOpenOptions.LoggerFactory"/>).</summary>
    internal ILoggerFactory LoggerFactory { get; }

    /// <summary>Logger of the page, record, long-value and catalog readers.</summary>
    internal ILogger<EseDatabase> Logger { get; }

    /// <summary>Number of pages the file can hold (an upper bound for any chain walk).</summary>
    internal long PageCountBound { get; }

    /// <summary>Database page size in bytes.</summary>
    internal int CbPage { get; }

    /// <summary>Database page size in bytes.</summary>
    public uint PageSize => Header.PageSize;

    /// <summary>All tables from the catalog, system tables included, ordered by objid.</summary>
    public IReadOnlyList<TableDef> Tables => _tables;

    /// <summary>User tables (not JET_bitObjectSystem, not template tables), in objid order.</summary>
    public IEnumerable<TableDef> UserTables => _tables.Where(t => !t.ObjectFlags.HasFlag(ObjectFlags.System) && !t.ObjectFlags.HasFlag(ObjectFlags.TableTemplate));

    /// <summary>Pages changed by log replay (null for a clean database).</summary>
    internal PageOverlay? Overlay { get; private set; }

    /// <summary>
    /// Opens the database file at <paramref name="path"/> read-only (shared, so a live file can be read) and returns its
    /// logical contents. A clean database is read from its pages. A dirty-shutdown database has its logs replayed in memory
    /// and its uncommitted sessions undone; the checkpoint and log files are taken from the directory of
    /// <paramref name="path"/>. Nothing is written to any file. <see cref="EseOpenOptions.Recovery"/> selects other modes.
    /// </summary>
    public static EseDatabase Open(string path, EseOpenOptions? options = null) =>
        OpenCore(EseContext.FromDatabasePath(path), ownsContext: true, options ?? EseOpenOptions.Default).Db;

    /// <summary>
    /// Opens the database described by <paramref name="context"/> (database, and for a dirty database its checkpoint and
    /// log parts). The context stays owned by the caller and must outlive the returned database.
    /// </summary>
    public static EseDatabase Open(EseContext context, EseOpenOptions? options = null) => Open(context, leaveOpen: true, options);

    /// <summary>
    /// Opens the database described by <paramref name="context"/>. With <paramref name="leaveOpen"/> false the context
    /// belongs to the database from here on: it is disposed with it, and also when the open fails.
    /// </summary>
    public static EseDatabase Open(EseContext context, bool leaveOpen, EseOpenOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        return OpenCore(context, ownsContext: !leaveOpen, options ?? EseOpenOptions.Default).Db;
    }

    /// <summary>Opens a database that must be clean (dbstate 3); a dirty database is refused.</summary>
    public static EseDatabase OpenClean(string path, EseOpenOptions? options = null) =>
        Open(path, (options ?? EseOpenOptions.Default) with { Recovery = EseRecoveryMode.RequireClean });

    /// <summary>
    /// Opens the database with the replay statistics. For a dirty database the logs are replayed; with
    /// <paramref name="undo"/> false the uncommitted sessions are not undone (negative control, not a correct read).
    /// </summary>
    public static (EseDatabase Db, Redo.ReplayStats Stats) OpenWithReplay(string path, bool undo = true, EseOpenOptions? options = null) =>
        OpenCore(EseContext.FromDatabasePath(path), ownsContext: true,
            (options ?? EseOpenOptions.Default) with { Recovery = undo ? EseRecoveryMode.Replay : EseRecoveryMode.RedoOnly });

    /// <summary>As <see cref="OpenWithReplay(string, bool, EseOpenOptions?)"/> for a caller-owned context.</summary>
    public static (EseDatabase Db, Redo.ReplayStats Stats) OpenWithReplay(EseContext context, EseOpenOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        return OpenCore(context, ownsContext: false, options ?? EseOpenOptions.Default);
    }

    /// <summary>
    /// Negative control: a dirty database opened with no replay (the pages as they are on disk). The catalog is loaded
    /// from those pages, so the result shows what the file alone holds.
    /// </summary>
    public static EseDatabase OpenRaw(string path, EseOpenOptions? options = null) =>
        Open(path, (options ?? EseOpenOptions.Default) with { Recovery = EseRecoveryMode.None });

    private static (EseDatabase Db, Redo.ReplayStats Stats) OpenCore(EseContext context, bool ownsContext, EseOpenOptions options)
    {
        bool allowDirty = options.Recovery != EseRecoveryMode.RequireClean;
        bool replay = options.Recovery is EseRecoveryMode.Replay or EseRecoveryMode.RedoOnly;
        EseDatabase? db = null;
        try
        {
            var header = DatabaseHeader.Read(context.Database, allowDirty, out ShadowedHeaderStatus status, out bool copiesDiffer);
            db = new EseDatabase(context, ownsContext, header, status, copiesDiffer, options);
            Redo.ReplayStats stats = new();
            if (replay)
            {
                var overlay = new PageOverlay();
                db.Overlay = overlay;
                if (header.DbState == JetDbState.DirtyShutdown)
                {
                    stats = RedoEngine.Run(db, context, overlay, undo: options.Recovery == EseRecoveryMode.Replay);
                }
            }

            db._tables.AddRange(EseCatalog.Load(db));
            return (db, stats);
        }
        catch (Exception ex)
        {
            if (db is not null)
            {
                db.Dispose();
            }
            else if (ownsContext)
            {
                context.Dispose();
            }

            if (EseGuard.IsBackstop(ex))
            {
                throw EseGuard.Convert(db?.Diagnostics, ex);
            }

            throw;
        }
    }

    /// <summary>Diagnostic open: header only (dirty allowed), no replay and no catalog. Used by pagedump.</summary>
    internal static EseDatabase OpenRawDirty(string path, EseOpenOptions? options = null)
    {
        var context = new EseContext(EseFile.FromPath(path));
        try
        {
            var header = DatabaseHeader.Read(context.Database, allowDirty: true, out ShadowedHeaderStatus status, out bool copiesDiffer);
            return new EseDatabase(context, ownsContext: true, header, status, copiesDiffer, options ?? EseOpenOptions.Default);
        }
        catch
        {
            context.Dispose();
            throw;
        }
    }

    internal void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    /// <summary>Releases the database (and, when opened by path or with a context it owns, its files). Not safe to call concurrently with reads; further use throws <see cref="ObjectDisposedException"/>.</summary>
    public void Dispose()
    {
        _disposed = true;
        if (_ownsContext)
        {
            _context.Dispose();
        }
    }
}