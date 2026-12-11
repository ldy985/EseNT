using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using EseNT.Core.Diagnostics;
using EseNT.Core.Exceptions;
using EseNT.Core.Keys;
using EseNT.Core.Pages;
using EseNT.Core.Records;
using EseNT.Core.Schema;
using EseNT.Core.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace EseNT.Core;

/// <summary>
/// A read-only ESE (Windows Extensible Storage Engine) database file. Clean (dbstate 3) and dirty-shutdown (dbstate 2)
/// files are both supported; a dirty file is replayed in memory (see <see cref="Open(EseContext, EseOpenOptions?)"/>).
/// Format knowledge comes only from the spec documents under N:\refs\esent\findings\ (see SPEC_GAPS.md).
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
        LoggerFactory = options.LoggerFactory ?? NullLoggerFactory.Instance;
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
            Core.Diagnostics.EseLog.HeaderShadowUsed(Logger);
        }
        else if (headerCopiesDiffer)
        {
            Core.Diagnostics.EseLog.HeaderCopiesDiffer(Logger);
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
    internal Redo.PageOverlay? Overlay { get; private set; }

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
    public static EseDatabase Open(EseContext context, EseOpenOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        return OpenCore(context, ownsContext: false, options ?? EseOpenOptions.Default).Db;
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
                var overlay = new Redo.PageOverlay();
                db.Overlay = overlay;
                if (header.DbState == JetDbState.DirtyShutdown)
                {
                    stats = Redo.RedoEngine.Run(db, context, overlay, undo: options.Recovery == EseRecoveryMode.Replay);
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

    /// <summary>
    /// Reads page <paramref name="pgno"/> for replay: zero or beyond-EOF pages are empty; others are checksum-verified
    /// (page.md 4), with single-bit correction when the option is set. Not cached.
    /// </summary>
    internal Redo.PageImage LoadPageForReplay(uint pgno)
    {
        ThrowIfDisposed();
        long offset = (pgno + 1L) * CbPage;
        if (pgno < 1 || offset + CbPage > _length)
        {
            return Redo.PageImage.Empty(pgno, CbPage);
        }

        byte[] buf = new byte[CbPage];
        ReadFully(offset, buf);
        if (buf.AsSpan().IndexOfAnyExcept((byte)0) < 0)
        {
            return Redo.PageImage.Empty(pgno, CbPage);
        }

        VerifyOrCorrect(buf, pgno, "replay: ");
        return Redo.PageImage.FromBytes(pgno, CbPage, buf);
    }

    /// <summary>Verifies the page; on failure and when enabled corrects a single-bit error in <paramref name="buf"/>.</summary>
    private void VerifyOrCorrect(byte[] buf, uint pgno, string what)
    {
        if (EseChecksum.VerifyPage(buf, pgno, CbPage, out string? reason))
        {
            return;
        }

        if (Options.CorrectSingleBitErrors)
        {
            if (EseChecksum.TryCorrectPage(buf, pgno, CbPage, out int bit, out int count, out string? why))
            {
                Core.Diagnostics.EseLog.PageCorrectedOnRead(Logger);
                Diagnostics.PageCorrected(pgno, count, bit);
                return;
            }

            Core.Diagnostics.EseLog.PageChecksumNotCorrectable(Logger);
            throw new EseCorruptException($"{what}page {pgno}: {reason}; not correctable: {why}");
        }

        Core.Diagnostics.EseLog.PageChecksumBad(Logger);
        throw new EseCorruptException($"{what}page {pgno}: {reason}");
    }

    /// <summary>Result of <see cref="VerifyAllPages"/>.</summary>
    /// <param name="Total">Pages in the file after the two header pages.</param>
    /// <param name="Zero">All-zero (uninitialized) pages.</param>
    /// <param name="Ok">Non-zero pages whose checksum and pgno verify (including corrected pages).</param>
    /// <param name="Bad">Non-zero pages that fail verification.</param>
    /// <param name="FirstFailure">Description of the first failing page, if any.</param>
    /// <param name="Corrected">Pages counted in Ok that needed single-bit correction (only with the option).</param>
    public readonly record struct PageScan(int Total, int Zero, int Ok, int Bad, string? FirstFailure, int Corrected = 0);

    /// <summary>
    /// Verifies the checksum of every page in the file (page.md 4.3-4.7), independent of the B-tree. Header pages
    /// (pgno -1 and 0) are not included.
    /// </summary>
    public PageScan VerifyAllPages()
    {
        ThrowIfDisposed();
        int total = 0, zero = 0, ok = 0, bad = 0, corrected = 0;
        string? first = null;
        byte[] buf = new byte[CbPage];
        for (uint pgno = 1; (pgno + 2L) * CbPage <= _length; pgno++)
        {
            total++;
            ReadFully((pgno + 1L) * CbPage, buf);
            if (buf.AsSpan().IndexOfAnyExcept((byte)0) < 0)
            {
                zero++;
                continue;
            }

            if (EseChecksum.VerifyPage(buf, pgno, CbPage, out string? reason))
            {
                ok++;
            }
            else if (Options.CorrectSingleBitErrors
                     && EseChecksum.TryCorrectPage(buf, pgno, CbPage, out int bit, out int count, out _))
            {
                ok++;
                corrected++;
                Diagnostics.PageCorrected(pgno, count, bit);
            }
            else
            {
                bad++;
                first ??= $"pgno {pgno}: {reason}";
            }
        }

        return new PageScan(total, zero, ok, bad, first, corrected);
    }

    /// <summary>Finds a table by name (case-insensitive, catalog.md 4.6).</summary>
    public bool TryFindTable(string name, [NotNullWhen(true)] out TableDef? table)
    {
        foreach (var t in _tables)
        {
            if (string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                table = t;
                return true;
            }
        }

        table = null;
        return false;
    }

    /// <summary>
    /// Returns every row of a table in primary-key (leaf chain) order, one at a time as the enumeration advances. All
    /// columns are decoded; a long value stored outside its record is returned as an <see cref="EseLongValue"/> handle and
    /// is read only when the handle is used (<see cref="EseLongValue.OpenRead"/>, <see cref="EseLongValue.GetValue"/>).
    /// Use <see cref="EseReadOptions.Materialized"/> to get every long value decoded in the row instead.
    /// </summary>
    /// <exception cref="EseUnsupportedException">The table is a template table (holds no rows) or a derived table of an ESE97 template.</exception>
    /// <exception cref="EseException">Any malformed data (raised while enumerating).</exception>
    public IEnumerable<Row> ReadRows(TableDef table) => ReadRows(table, EseReadOptions.Default);

    /// <summary>
    /// Returns the rows of a table one at a time, in primary-key order or in the order of
    /// <see cref="EseReadOptions.Index"/>, optionally bounded by <see cref="EseReadOptions.StartKey"/>,
    /// <see cref="EseReadOptions.KeyPrefix"/> and <see cref="EseReadOptions.EndKey"/>, decoding only the columns selected by <paramref name="options"/>. Unless <see cref="EseLongValueMode.Materialize"/> is selected, separated long values are
    /// left unread (they are returned as <see cref="EseLongValue"/> handles that can be streamed).
    /// </summary>
    /// <exception cref="ArgumentException">A projected column or the index does not belong to <paramref name="table"/>.</exception>
    /// <exception cref="EseUnsupportedException">The table is a template table (holds no rows) or a derived table of an ESE97 template.</exception>
    /// <exception cref="EseException">Any malformed data (raised while enumerating).</exception>
    public IEnumerable<Row> ReadRows(TableDef table, EseReadOptions options)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(options);
        int[]? projection = Prepare(table, ref options);
        if (options.Index is { } index && !table.Indexes.Contains(index))
        {
            throw new ArgumentException($"index {index.Name} is not an index of table {table.Name}", nameof(options));
        }

        return ReadRowsCore(table, options, projection);
    }

    /// <summary>
    /// Finds the row with exactly this primary key (the bytes of <see cref="Row.Key"/>, <see cref="IndexEntry.Bookmark"/> or
    /// <see cref="EseDatabase.MakeKey"/> for the primary index) by descending the tree; false when there is none.
    /// <paramref name="options"/> selects columns and the long-value mode; its index and key settings are not used.
    /// </summary>
    /// <exception cref="EseUnsupportedException">The table is a template table or a derived table of an ESE97 template.</exception>
    /// <exception cref="EseException">Any malformed data.</exception>
    public bool TryFindRow(TableDef table, ReadOnlySpan<byte> key, out Row row, EseReadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(table);
        options ??= EseReadOptions.Default;
        int[]? projection = Prepare(table, ref options);
        var cursor = new BTreeCursor(this, table.PgnoFdp, table.Objid, expectLongValue: false);
        if (!cursor.Seek(key))
        {
            row = default;
            return false;
        }

        row = MakeRow(cursor, table, options, projection, Wanted(table, projection), indexKey: null);
        return true;
    }

    /// <summary>
    /// Finds the row whose primary-key columns have these values (one per key segment, in order); false when there is none.
    /// See <see cref="EseDatabase.MakeKey"/> for the value types and for what cannot be looked up this way.
    /// </summary>
    /// <exception cref="ArgumentException">The number of values differs from the number of key segments, or a value does not fit.</exception>
    /// <exception cref="EseUnsupportedException">The table has no primary index, or its key cannot be built.</exception>
    public bool TryFindRowByValues(TableDef table, out Row row, params ReadOnlySpan<object?> keyValues)
    {
        ArgumentNullException.ThrowIfNull(table);
        IndexDef primary = table.PrimaryIndex
            ?? throw new EseUnsupportedException($"table {table.Name} has no primary index (its rows are keyed by an engine counter)");
        if (keyValues.Length != primary.Segments.Count)
        {
            throw new ArgumentException($"the primary key of {table.Name} has {primary.Segments.Count} segments; {keyValues.Length} values given", nameof(keyValues));
        }

        return TryFindRow(table, EseKey.Make(SortTable, table, primary, keyValues), out row);
    }

    /// <summary>
    /// The sorting weight table used for keys of Unicode text segments: the context's (<see cref="EseContext.SortTable"/>)
    /// unless set here. Without one such keys cannot be built; everything else works.
    /// </summary>
    public EseSortTable? SortTable
    {
        get => field ?? _context.SortTable;
        set;
    }

    /// <summary>Builds a key as <see cref="EseKey"/> does, with this database's <see cref="SortTable"/> for Unicode text segments.</summary>
    public byte[] MakeKey(TableDef table, IndexDef index, params ReadOnlySpan<object?> values) => EseKey.Make(SortTable, table, index, values);

    /// <summary>
    /// Builds a key as <see cref="MakeKey"/> does when every segment of <paramref name="index"/> can be built
    /// (<see cref="CanMakeKey"/>); false when one cannot, for example Unicode text without a matching <see cref="SortTable"/>.
    /// </summary>
    /// <exception cref="ArgumentException">A value does not fit its key column.</exception>
    public bool TryMakeKey(TableDef table, IndexDef index, [NotNullWhen(true)] out byte[]? key, params ReadOnlySpan<object?> values)
    {
        if (!CanMakeKey(table, index))
        {
            key = null;
            return false;
        }

        key = MakeKey(table, index, values);
        return true;
    }

    /// <summary>True when <see cref="MakeKey"/> can build every segment of <paramref name="index"/>.</summary>
    public bool CanMakeKey(TableDef table, IndexDef index) => EseKey.CanMake(table, index, SortTable);

    /// <summary>
    /// The index <see cref="FindRows(TableDef, ColumnDef, object?, EseReadOptions?, bool)"/> uses to find the rows whose
    /// <paramref name="column"/> has a value (<paramref name="forNull"/>: is NULL): one that starts with the column, holds
    /// every such row and whose keys this reader can build. The primary index is preferred, then the index with the fewest
    /// segments. False when there is none (the rows are then found by a scan).
    /// </summary>
    /// <remarks>
    /// Left out: tuple and conditional indexes, an index that skips rows with NULL segments where that could hide a match,
    /// an index without the multi-valued flag on a multi-valued column (it holds first values only), and an index on
    /// Unicode text without a matching sorting weight table (<see cref="SortTable"/>).
    /// </remarks>
    public bool TryFindIndexFor(TableDef table, ColumnDef column, [NotNullWhen(true)] out IndexDef? best, bool forNull = false)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(column);
        best = null;
        foreach (IndexDef index in table.Indexes)
        {
            // A multi-valued column in an index without the Multivalued flag: only its first value is in the key.
            if (index.Segments.Count == 0 || index.Segments[0].ColumnId != column.ColumnId || index.IsConditional || index.HasTuples
                || (column.FieldFlags.HasFlag(FieldFlags.Multivalued) && !index.Fidb.HasFlag(IdbFlags.Multivalued))
                || EseKey.Obstacle(table, index, SortTable) is not null)
            {
                continue;
            }

            // An index made with IgnoreNull / IgnoreFirstNull / IgnoreAnyNull has no entry for some rows (catalog.md 2.5b).
            bool someNulls = index.Segments.Count == 1 || index.Fidb.HasFlag(IdbFlags.AllowSomeNulls);
            bool complete = forNull
                ? someNulls && index.Fidb.HasFlag(IdbFlags.AllowFirstNull) && index.Fidb.HasFlag(IdbFlags.AllowAllNulls)
                : someNulls;
            bool primary = index.Fidb.HasFlag(IdbFlags.Primary);
            bool bestPrimary = best is not null && best.Fidb.HasFlag(IdbFlags.Primary);
            if (complete && (best is null || (primary && !bestPrimary)
                || (primary == bestPrimary && index.Segments.Count < best.Segments.Count)))
            {
                best = index;
            }
        }

        return best is not null;
    }

    /// <summary>
    /// Returns the rows whose <paramref name="column"/> equals <paramref name="value"/> (null: the rows where it is NULL),
    /// one at a time. An index that starts with the column is used when there is one
    /// (<see cref="TryFindIndexFor"/>), else every row is read and compared. For a multi-valued column a row matches when
    /// any of its values does, and is returned once.
    /// </summary>
    /// <param name="table">The table.</param>
    /// <param name="column">A column of the table.</param>
    /// <param name="value">The value: the type the reader returns for the column, or one convertible to it.</param>
    /// <param name="options">Columns and long-value mode of the rows returned; its index and key bounds are not used. Null: the defaults.</param>
    /// <param name="exact">
    /// True (default): the stored value must be equal (text: the same characters; binary: the same bytes), whichever way
    /// the rows are found. False: rows are matched as the index compares them - text as its locale and flags say (the
    /// engine default ignores case, kana type and width), any value by its beginning up to the index's key size - and an
    /// index is required.
    /// </param>
    /// <exception cref="ArgumentException">The column is not a column of the table, or the value cannot be a value of the column.</exception>
    /// <exception cref="EseUnsupportedException"><paramref name="exact"/> is false and no index can be used.</exception>
    public IEnumerable<Row> FindRows(TableDef table, ColumnDef column, object? value, EseReadOptions? options = null, bool exact = true)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(column);
        if (!table.Columns.Contains(column))
        {
            throw new ArgumentException($"column {column.Name} is not a column of table {table.Name}", nameof(column));
        }

        if (value is EseLongValue lv)
        {
            value = lv.GetValue();
        }

        EseReadOptions result = (options ?? EseReadOptions.Default) with { Index = null, StartKey = null, KeyPrefix = null, EndKey = null };
        if (!TryFindIndexFor(table, column, out IndexDef? index, forNull: value is null) && !exact)
        {
            throw new EseUnsupportedException($"no index of table {table.Name} can be used to compare column {column.Name}; only exact matching is possible");
        }

        // Building a key checks that the value can be a value of the column, before anything is read - also when the rows
        // are then found by a scan (a one-segment key over the column, as a plain ascending index would have).
        byte[]? prefix = index is null ? null : MakeKey(table, index, value);
        byte[]? wanted = value is null ? null : EseKey.ExactForm(column, value);
        return FindRowsCore(table, column, wanted, result, exact, index, prefix);
    }

    /// <summary><see cref="FindRows(TableDef, ColumnDef, object?, EseReadOptions?, bool)"/> by column name (case-insensitive).</summary>
    /// <exception cref="ArgumentException">The table has no such column.</exception>
    public IEnumerable<Row> FindRows(TableDef table, string columnName, object? value, EseReadOptions? options = null, bool exact = true)
    {
        ArgumentNullException.ThrowIfNull(table);
        if (!table.TryFindColumn(columnName, out ColumnDef? column))
        {
            throw new ArgumentException($"table {table.Name} has no column {columnName}", nameof(columnName));
        }

        return FindRows(table, column, value, options, exact);
    }

    private IEnumerable<Row> FindRowsCore(TableDef table, ColumnDef column, byte[]? wanted, EseReadOptions result, bool exact, IndexDef? index, byte[]? prefix)
    {
        // Candidates are read with the one column only; a match is then fetched as the caller wants it.
        var candidates = new EseReadOptions { Columns = [column], Index = index is not null && !index.Fidb.HasFlag(IdbFlags.Primary) ? index : null, KeyPrefix = prefix };
        HashSet<string>? seen = index is not null && index.Fidb.HasFlag(IdbFlags.Multivalued) ? [] : null;
        foreach (Row candidate in ReadRows(table, candidates))
        {
            if ((exact || index is null) && !ValueMatches(column, candidate.Values[0], wanted))
            {
                continue;
            }

            if (seen is not null && !seen.Add(Convert.ToHexString(candidate.Key)))
            {
                continue;
            }

            if (TryFindRow(table, candidate.Key, out Row row, result))
            {
                yield return row;
            }
        }
    }

    /// <summary>Exact equality of a stored value (any of the values of a multi-valued column) and the wanted one (<see cref="EseKey.ExactForm"/>; null: NULL).</summary>
    private static bool ValueMatches(ColumnDef column, object? stored, byte[]? wanted) => stored switch
    {
        null => wanted is null,
        object?[] many => many.Any(v => v is not null && ValueMatches(column, v, wanted)),
        _ => wanted is not null && EseKey.ExactForm(column, stored).AsSpan().SequenceEqual(wanted),
    };

    /// <summary>
    /// Returns the entries of an index in key order without fetching rows: key and bookmark (<see cref="TryFindRow"/> takes the
    /// bookmark). Optional bounds as in <see cref="EseReadOptions.StartKey"/>, <see cref="EseReadOptions.KeyPrefix"/> and
    /// <see cref="EseReadOptions.EndKey"/>.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="index"/> is not an index of <paramref name="table"/>.</exception>
    /// <exception cref="EseException">Any malformed data (raised while enumerating).</exception>
    public IEnumerable<IndexEntry> ReadIndex(TableDef table, IndexDef index, byte[]? startKey = null, byte[]? keyPrefix = null, byte[]? endKey = null)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(index);
        ThrowIfDisposed();
        if (!table.Indexes.Contains(index))
        {
            throw new ArgumentException($"index {index.Name} is not an index of table {table.Name}", nameof(index));
        }

        if (table.ObjectFlags.HasFlag(ObjectFlags.TableTemplate))
        {
            throw new EseUnsupportedException($"table {table.Name} is a template table; it holds no rows");
        }

        return ReadIndexCore(table, index, new KeyRange(startKey, keyPrefix, endKey));
    }

    /// <summary>Bounds of a key-ordered read (<see cref="EseReadOptions.StartKey"/>, KeyPrefix, EndKey).</summary>
    private readonly record struct KeyRange(byte[]? StartKey, byte[]? Prefix, byte[]? EndKey)
    {
        /// <summary>Where to seek: the greater of the start key and the prefix; null for the beginning of the tree.</summary>
        public byte[]? Start => StartKey is null || (Prefix is not null && Prefix.AsSpan().SequenceCompareTo(StartKey) > 0) ? Prefix : StartKey;

        /// <summary>False for the first key past the range (keys arrive in order, so the read ends there).</summary>
        public bool Contains(ReadOnlySpan<byte> key) =>
            (Prefix is null || key.StartsWith(Prefix))
            && (EndKey is null || key.SequenceCompareTo(EndKey) <= 0 || key.StartsWith(EndKey));
    }

    private IEnumerable<IndexEntry> ReadIndexCore(TableDef table, IndexDef index, KeyRange range)
    {
        bool primary = index.Fidb.HasFlag(IdbFlags.Primary);
        BTreeCursor cursor = primary
            ? new BTreeCursor(this, table.PgnoFdp, table.Objid, expectLongValue: false)
            : new BTreeCursor(this, index.PgnoFdp, index.Objid, expectLongValue: false, uniqueKeys: false);
        bool more = Start(cursor, range.Start);
        while (more)
        {
            if (!range.Contains(cursor.Key))
            {
                yield break;
            }

            byte[] key = cursor.Key.ToArray();
            yield return new IndexEntry(key, primary ? key : cursor.Data.ToArray());
            more = Advance(cursor, first: false);
        }
    }

    /// <summary>Checks that the rows of <paramref name="table"/> can be read and resolves the projection to column positions.</summary>
    private int[]? Prepare(TableDef table, ref EseReadOptions options)
    {
        ThrowIfDisposed();
        if (table.ObjectFlags.HasFlag(ObjectFlags.TableTemplate))
        {
            throw new EseUnsupportedException($"table {table.Name} is a template table; it holds no rows");
        }

        if (table.IsEse97Derived)
        {
            throw new EseUnsupportedException(
                $"table {table.Name} derives from an ESE97 template (template columns lack ffieldTemplateColumnESE98): " +
                "its tagged-column derived-bit rule is not implemented (record.md 4.x); refusing instead of returning wrong values");
        }

        if (options.Columns is not { } columns)
        {
            return null;
        }

        // Copied once: the rows must not change when the caller changes its list afterwards.
        columns = [.. columns];
        options = options with { Columns = columns };
        int[] projection = new int[columns.Count];
        for (int i = 0; i < columns.Count; i++)
        {
            int index = table.Columns.IndexOf(columns[i]);
            if (index < 0)
            {
                throw new ArgumentException($"column {columns[i]?.Name} is not a column of table {table.Name}", nameof(options));
            }

            projection[i] = index;
        }

        return projection;
    }

    private static bool[]? Wanted(TableDef table, int[]? projection)
    {
        if (projection is null)
        {
            return null;
        }

        bool[] wanted = new bool[table.Columns.Count];
        foreach (int index in projection)
        {
            wanted[index] = true;
        }

        return wanted;
    }

    private IEnumerable<Row> ReadRowsCore(TableDef table, EseReadOptions options, int[]? projection)
    {
        bool[]? wanted = Wanted(table, projection);
        var cursor = new BTreeCursor(this, table.PgnoFdp, table.Objid, expectLongValue: false);
        var range = new KeyRange(options.StartKey, options.KeyPrefix, options.EndKey);
        if (options.Index is not { } index || index.Fidb.HasFlag(IdbFlags.Primary))
        {
            bool more = Start(cursor, range.Start);
            while (more && range.Contains(cursor.Key))
            {
                yield return MakeRow(cursor, table, options, projection, wanted, indexKey: null);
                more = Advance(cursor, first: false);
            }

            yield break;
        }

        // Secondary index order: every entry's data is the primary key of its row (keys.md 2.7).
        foreach (IndexEntry entry in ReadIndexCore(table, index, range))
        {
            ThrowIfDisposed();
            if (!cursor.Seek(entry.Bookmark))
            {
                throw new EseCorruptException(
                    $"table {table.Name} index {index.Name}: no row with the bookmark {Convert.ToHexString(entry.Bookmark)} of key {Convert.ToHexString(entry.Key)}");
            }

            yield return MakeRow(cursor, table, options, projection, wanted, entry.Key);
        }
    }

    /// <summary>Positions a cursor on the first node (no key) or on the first node at or after <paramref name="key"/>.</summary>
    private bool Start(BTreeCursor cursor, byte[]? key)
    {
        if (key is null)
        {
            return Advance(cursor, first: true);
        }

        ThrowIfDisposed();
        cursor.Seek(key);
        return cursor.HasCurrent;
    }

    private bool Advance(BTreeCursor cursor, bool first)
    {
        ThrowIfDisposed();
        return first ? cursor.MoveFirst() : cursor.MoveNext();
    }

    private Row MakeRow(BTreeCursor cursor, TableDef table, EseReadOptions options, int[]? projection, bool[]? wanted, byte[]? indexKey)
    {
        try
        {
            bool defer = options.LongValues == EseLongValueMode.Deferred;
            object?[] all = RecordDecoder.Decode(this, table, cursor.Data, wanted, defer);
            byte[] key = cursor.Key.ToArray();
            if (projection is null)
            {
                return new Row(table, key, all) { IndexKey = indexKey };
            }

            var values = new object?[projection.Length];
            for (int i = 0; i < projection.Length; i++)
            {
                values[i] = all[projection[i]];
            }

            return new Row(table, key, values, options.Columns) { IndexKey = indexKey };
        }
        catch (Exception ex) when (EseGuard.IsBackstop(ex))
        {
            throw EseGuard.Convert(Diagnostics, ex);
        }
    }

    /// <summary>
    /// Reads and checksum-verifies page <paramref name="pgno"/>. Page N is at file offset (N+1)*pageSize (page.md 4.1).
    /// Verified pages are cached (bounded); the returned <see cref="Page"/> must be treated as immutable.
    /// </summary>
    internal Page ReadPage(uint pgno, uint? expectedObjid)
    {
        ThrowIfDisposed();
        if (pgno < 1)
        {
            throw new EseCorruptException($"invalid page number {pgno}");
        }

        var page = LoadVerified(pgno);
        if (expectedObjid is uint oid && page.Header.ObjidFdp != oid)
        {
            Core.Diagnostics.EseLog.PageObjidMismatch(Logger);
            throw new EseCorruptException($"page {pgno}: objidFDP {page.Header.ObjidFdp} != expected {oid}");
        }

        return page;
    }

    private Page LoadVerified(uint pgno)
    {
        if (_cache.TryGet(pgno, out var cached))
        {
            return cached;
        }

        Page page;
        byte[]? overlayBytes = null;
        if (Overlay is { } ov)
        {
            lock (_overlayLock)
            {
                overlayBytes = ov.BytesFor(pgno);
            }
        }

        if (overlayBytes is not null)
        {
            // Pages changed by log replay come from the overlay (redo.md 3.4); the file is not consulted for them.
            if (overlayBytes.Length != CbPage)
            {
                throw new EseCorruptException($"overlay page {pgno} has {overlayBytes.Length} bytes");
            }

            Core.Diagnostics.EseLog.PageFromOverlay(Logger);
            page = new Page(pgno, CbPage, overlayBytes);
        }
        else
        {
            long offset = (pgno + 1L) * CbPage;
            if (offset + CbPage > _length)
            {
                throw new EseCorruptException($"page {pgno} lies beyond the end of the file");
            }

            byte[] buf = new byte[CbPage];
            ReadFully(offset, buf);
            if (buf.AsSpan().IndexOfAnyExcept((byte)0) < 0)
            {
                Core.Diagnostics.EseLog.PageUninitialized(Logger);
                throw new EseCorruptException($"page {pgno} is uninitialized (all zero)");
            }

            VerifyOrCorrect(buf, pgno, "");
            page = new Page(pgno, CbPage, buf);
            if (page.Header is PageHeader2 large && large.Pgno != pgno)
            {
                throw new EseCorruptException($"large page {pgno} holds pgno {large.Pgno} in PGHDR2");
            }

            Core.Diagnostics.EseLog.PageFromFile(Logger);
        }

        _cache.Add(page);
        return page;
    }

    private void ReadFully(long offset, Span<byte> buffer) => _file.ReadExactly(offset, buffer);

    /// <summary>
    /// Finds the LVROOT of a separated long value by key (BE LID, 4 or 8 bytes; longvalue.md 4.4), validates it and returns
    /// ulSize. The cursor is left on the root: the chunks follow it in offset order.
    /// </summary>
    /// <param name="table">Owning table (its LV tree and LVChunkMax are used).</param>
    /// <param name="lidKey">Big-endian LID bytes (4 for LID32, 8 for LID64, longvalue.md 2.2).</param>
    /// <param name="chunkSize">The table's LV chunk size.</param>
    /// <param name="cursor">Cursor on the LV tree, positioned on the root.</param>
    internal uint OpenLvRoot(TableDef table, byte[] lidKey, out uint chunkSize, out BTreeCursor cursor)
    {
        ThrowIfDisposed();
        if (table.LvPgnoFdp == 0)
        {
            throw new EseCorruptException($"table {table.Name} has a separated value but no LV tree in the catalog");
        }

        chunkSize = ChunkSize(table);
        cursor = new BTreeCursor(this, table.LvPgnoFdp, table.LvObjid, expectLongValue: true);
        if (!cursor.Seek(lidKey))
        {
            throw new EseCorruptException($"table {table.Name}: LV root for LID {Convert.ToHexString(lidKey)} not found");
        }

        var root = new LvRoot(cursor.Data);
        uint refCount = root.Reference;
        uint size = root.UlSize;
        LvRootFlags fFlags = root.Flags;
        if (fFlags.HasFlag(LvRootFlags.Encrypted))
        {
            throw new EseUnsupportedException("encrypted long value (LVROOT2 fLVEncrypted); refused");
        }

        if (fFlags != 0)
        {
            throw new EseUnsupportedException($"LVROOT2 flags 0x{(byte)fFlags:X2} have unknown bits (only 0x01 = encrypted is defined)");
        }

        if (refCount == 0xFFFFFFFF)
        {
            throw new EseCorruptException("LVROOT ulReference = 0xFFFFFFFF (partially deleted LV)");
        }

        if (refCount == 0)
        {
            throw new EseCorruptException("LVROOT ulReference = 0 (unreferenced LV, not returned)");
        }

        return size;
    }

    /// <summary>
    /// Validates the LV chunk the cursor is on (it must belong to <paramref name="lidKey"/> and start at
    /// <paramref name="off"/>) and returns the size of its plain bytes: min(chunk size, bytes left).
    /// </summary>
    internal static int CheckLvChunk(BTreeCursor cursor, ReadOnlySpan<byte> lidKey, long off, uint size, uint chunkSize)
    {
        ReadOnlySpan<byte> ck = cursor.Key;
        if (ck.Length != lidKey.Length + 4 || !ck.StartsWith(lidKey))
        {
            throw new EseCorruptException("LV chunk key does not belong to the LID being read");
        }

        uint chunkOffset = BinaryPrimitives.ReadUInt32BigEndian(ck[lidKey.Length..]);
        if (chunkOffset != off)
        {
            throw new EseCorruptException($"LV chunk offset {chunkOffset} != expected {off}");
        }

        return (int)Math.Min(chunkSize, size - off);
    }

    /// <summary>
    /// Writes the plain bytes of the LV chunk the cursor is on to <paramref name="destination"/>, whose length is the size
    /// <see cref="CheckLvChunk"/> returned: stored as is, or decompressed when the node is shorter than that (longvalue.md 4.3).
    /// </summary>
    internal static void ReadLvChunk(BTreeCursor cursor, Span<byte> destination)
    {
        ReadOnlySpan<byte> data = cursor.Data;
        int expected = destination.Length;
        if (data.Length == expected)
        {
            data.CopyTo(destination);
            return;
        }

        if (data.Length > expected)
        {
            throw new EseCorruptException($"LV chunk of {data.Length} bytes exceeds expected {expected}");
        }

        int plain = EseCompression.GetDecompressedSize(data);
        if (plain != expected)
        {
            // Decoded for its own errors first, as before the size was known up front: a damaged stream is reported as such.
            EseCompression.Decompress(data);
            throw new EseCorruptException($"LV chunk decompressed to {plain} bytes, expected {expected}");
        }

        EseCompression.Decompress(data, destination);
    }

    /// <summary><see cref="ReadLongValue"/> for callers outside a row read: unexpected exceptions become <see cref="EseCorruptException"/>.</summary>
    internal byte[] ReadLongValueGuarded(TableDef table, byte[] lidKey)
    {
        try
        {
            return ReadLongValue(table, lidKey);
        }
        catch (Exception ex) when (EseGuard.IsBackstop(ex))
        {
            throw EseGuard.Convert(Diagnostics, ex);
        }
    }

    /// <summary>
    /// Retrieves a separated long value completely (longvalue.md 4.4): the root, then the chunks in offset order. The
    /// declared size is never trusted for allocation: the output buffer grows (doubling) only as chunks are actually found,
    /// and the chunk loop is bounded by the declared size, which must fit a .NET array.
    /// </summary>
    /// <param name="table">Owning table (its LV tree and LVChunkMax are used).</param>
    /// <param name="lidKey">Big-endian LID bytes (4 for LID32, 8 for LID64, longvalue.md 2.2).</param>
    internal byte[] ReadLongValue(TableDef table, byte[] lidKey)
    {
        uint size = OpenLvRoot(table, lidKey, out uint chunkSize, out BTreeCursor cursor);
        if (size > (uint)Array.MaxLength)
        {
            throw new EseUnsupportedException($"long value of {size} bytes exceeds the maximum array length");
        }

        byte[] output = new byte[Math.Min(size, 4096u)];
        long written = 0;
        for (long off = 0; off < size; off += chunkSize)
        {
            if (!cursor.MoveNext())
            {
                throw new EseCorruptException($"LV ends after {written} of {size} bytes: missing chunk at offset {off}");
            }

            int expected = CheckLvChunk(cursor, lidKey, off, size, chunkSize);
            if (off + expected > output.Length)
            {
                long newLen = Math.Max(off + expected, Math.Min((long)output.Length * 2, size));
                Array.Resize(ref output, (int)newLen);
            }

            ReadLvChunk(cursor, output.AsSpan((int)off, expected));
            written += expected;
        }

        if (output.Length != size)
        {
            Array.Resize(ref output, (int)size);
        }

        Core.Diagnostics.EseLog.LongValueRead(Logger);
        return output;
    }

    /// <summary>
    /// LV chunk size C: catalog LVChunkMax when positive, otherwise the page-size formula (longvalue.md 4.2). A negative or
    /// larger-than-page value is rejected.
    /// </summary>
    internal uint ChunkSize(TableDef table)
    {
        if (table.LvChunkMax < 0 || table.LvChunkMax > CbPage)
        {
            throw new EseCorruptException($"table {table.Name}: LVChunkMax {table.LvChunkMax} is outside 0..{CbPage}");
        }

        if (table.LvChunkMax != 0)
        {
            return (uint)table.LvChunkMax;
        }

        return CbPage switch
        {
            <= 8192 => (uint)(CbPage - 82),
            16384 => 4050,
            _ => 8150,
        };
    }

    /// <summary>Releases the database (and, when opened by path, its files). Not safe to call concurrently with reads; further use throws <see cref="ObjectDisposedException"/>.</summary>
    public void Dispose()
    {
        _disposed = true;
        if (_ownsContext)
        {
            _context.Dispose();
        }
    }
}