using System.Buffers.Binary;
using EseNT.Core.Exceptions;
using EseNT.Core.Log;
using EseNT.Core.Log.Records;
using EseNT.Core.Pages;
using EseNT.Core.Records;
using EseNT.Core.Storage;
using Microsoft.Extensions.Logging;

namespace EseNT.Core.Redo;

/// <summary>
/// Redo of the logs after the checkpoint over the read-only file (redo.md 3-5, 7) and undo of uncommitted sessions
/// (redo.md 6.4-6.5, 15.2). Pages are changed in the overlay only; nothing is written to any file.
/// </summary>
internal sealed class RedoEngine
{
    private readonly EseDatabase _db;
    private readonly ILogger<RedoEngine> _logger;
    private readonly PageOverlay _overlay;
    private readonly ReplayStats _stats = new();
    private readonly Dictionary<ushort, Session> _sessions = new();
    private readonly List<UndoEntry> _undo = new();
    private readonly bool _undoEnabled;
    private long _undoSeq;

    /// <summary>
    /// Attach position of the database (DBFILEHDR le_lgposAttach, set by a redone AttachDB record, logredo.cxx 12987 and
    /// ErrLGRIRedoAttachDb). A record at or before it is not redone (logredo.cxx FLGRICheckRedoConditionForAttachedDb).
    /// The on-disk value is not read: it precedes the checkpoint in every sample (SPEC_GAPS.md S-attach).
    /// </summary>
    private LgPos _attachPos;

    /// <summary>
    /// The dbid of this database in the log (LRPAGE_ dbid @3): from an AttachDB record or a log header's attach list whose
    /// signDb equals the database header's. Null until known.
    /// </summary>
    private byte? _dbid;

    /// <summary>dbids known to belong to other databases of the same log (their records are skipped, as the engine skips
    /// databases it does not recover).</summary>
    private readonly HashSet<byte> _otherDbids = new();

    private Signature _signDb;

    /// <summary>DBFILEHDR le_lGenMaxRequired: up to this generation a record may find its page already newer
    /// (FContainsDataFromFutureLogs, logredo.cxx 6345); beyond it every skipped page effect is an error.</summary>
    private int _genMaxRequired;

    private LgPos _curPos;

    /// <summary>True between a DetachDB of this database and its next AttachDB: its records are not redone.</summary>
    private bool _detached;

    private RedoEngine(EseDatabase db, PageOverlay overlay, bool undoEnabled)
    {
        _db = db;
        _logger = db.LoggerFactory.CreateLogger<RedoEngine>();
        _overlay = overlay;
        _undoEnabled = undoEnabled;
    }

    /// <summary>
    /// Per-procid transaction state (redo.md 3.6, 6.1). AfterFirstBT is set by the first Begin that is redone (pib.hxx
    /// FAfterFirstBT, logredo.cxx 7014); Begin, Commit, Rollback and Refresh do nothing before it, and node operations of
    /// the session are not redone before it (logredo.cxx ErrLGRICheckRedoCondition path, 2896).
    /// </summary>
    private sealed class Session
    {
        public byte Level { get; set; }
        public bool AfterFirstBT { get; set; }

        /// <summary>Open macros (pib.hxx FMacroGoing): records whose dbtime equals a macro's dbtime are buffered in it.</summary>
        public List<Macro> Macros { get; } = new();
    }

    /// <summary>One open macro: the buffered records whose dbtime equals the macro's dbtime (redo.md 6.3).</summary>
    private sealed class Macro
    {
        public required long Dbtime { get; init; }
        public List<LogRecord> Records { get; } = new();
    }

    /// <summary>
    /// Replays every record from the checkpoint to the end of the valid log. With <paramref name="undo"/> false the
    /// versioned operations of uncommitted sessions are kept (negative control only; not a correct read).
    /// </summary>
    public static ReplayStats Run(EseDatabase db, EseContext context, PageOverlay overlay, bool undo = true)
    {
        Signature signDb = db.Header.SignDb;
        int gmax = db.Header.LGenMaxRequired;
        var (log, start) = ReplaySource.Resolve(context, db.Header, db.LoggerFactory);
        var eng = new RedoEngine(db, overlay, undo) { _signDb = signDb, _genMaxRequired = gmax };
        if (log.TryGetHeader(start.Gen, out LogFileHeader? startHeader))
        {
            eng.NoteHeaderAttachments(startHeader);
        }

        log.OnGeneration = eng.NoteHeaderAttachments;
        LgPos? stop = db.Options.ReplayStopAt;
        bool allowPartial = db.Options.ReplayStopOnError;

        foreach (var rec in log.ReadFrom(start, gmax))
        {
            if (stop is LgPos sp && rec.Pos.CompareTo(sp) >= 0)
            {
                break;
            }

            try
            {
                eng.Process(rec);
            }
            catch (Exception ex) when (allowPartial && ex is EseCorruptException or EseUnsupportedException)
            {
                eng._stats.Error = $"{ex.Message}";
                break;
            }
        }

        return eng.Finish();
    }

    /// <summary>
    /// One versioned operation of a session (redo.md 6.5, 15.2): the inverse is applied by key when the session is rolled
    /// back. Unknown entries come from a versioned operation whose page effect was not redone (redo.md 6.2 needs the
    /// UndoInfo record for those); undoing one is an error.
    /// </summary>
    private sealed class UndoEntry
    {
        public required ushort Procid { get; init; }
        public required byte Level { get; set; }
        /// <summary>The record's rceid (LRNODE_ @0x20): the Undo record names the entry it undoes by this value.</summary>
        public required uint Rceid { get; init; }
        public required long Seq { get; init; }
        public required LrType Kind { get; init; }
        public required uint Pgno { get; init; }
        public required uint Objid { get; init; }
        public required byte[] Key { get; set; }
        public byte[]? OldData { get; set; }
        /// <summary>
        /// True when the operation's page effect was not redone, so its key was not recorded (redo.md 6.2). The Undo record
        /// that later undoes it carries the bookmark (the key), which supplies the key for kinds 29, 30 and 32.
        /// </summary>
        public bool Unknown { get; set; }
        public required string Where { get; init; }
        public byte[]? BmData { get; set; }
        /// <summary>Delta (37 / 93): the negated delta, added at Offset (Width 4 or 8) on undo (ver.cxx ErrVERIUndoDeltaPhysical).</summary>
        public long InverseDelta { get; init; }
        public int Offset { get; init; }
        public int Width { get; init; }
    }

    /// <summary>
    /// Records a versioned node operation of the session given by the record (LRNODE_: procid, level, rceid).
    /// Versioned means the LRPAGE_ flags have fLRPageVersioned (logapi.hxx:369).
    /// </summary>
    private void RecordUndo(LogRecord rec, uint pgno, uint objid, LrType kind, byte[]? key, byte[]? oldData, bool unknown,
        long inverseDelta = 0, int offset = 0, int width = 0, byte[]? bmData = null)
    {
        var node = new LrNode(rec.Data);
        if (!node.Page.Flags.HasFlag(LrPageFlags.Versioned))
        {
            return;
        }

        _undo.Add(new UndoEntry
        {
            Procid = node.Page.Procid,
            Level = node.Page.Level,
            Rceid = node.Rceid,
            Seq = ++_undoSeq,
            Kind = kind,
            Pgno = pgno,
            Objid = objid,
            Key = key ?? Array.Empty<byte>(),
            OldData = oldData,
            Unknown = unknown || key is null,
            Where = rec.Pos.ToString(),
            InverseDelta = inverseDelta,
            Offset = offset,
            Width = width,
            BmData = bmData,
        });
    }

    /// <summary>Commit (6) and Commit0 (9): entries move to the level committed to; committing to level 0 removes them.</summary>
    private void CommitTo(ushort procid, byte level)
    {
        if (level == 0)
        {
            _undo.RemoveAll(e => e.Procid == procid);
            return;
        }

        foreach (var e in _undo)
        {
            if (e.Procid == procid && e.Level > level)
            {
                e.Level = level;
            }
        }
    }

    /// <summary>
    /// Rollback (7): levelRollback is a count of levels to roll back, not a target level (logredo.cxx 7161:
    /// the engine loops while level is nonzero and the session is above level 0, calling ErrVERRollback). Each step undoes the session's entries of the current
    /// top level newest first, then lowers the level by one.
    /// </summary>
    private void RollbackLevels(ushort procid, int count)
    {
        var s = SessionOf(procid);
        for (int i = 0; i < count && s.Level > 0; i++)
        {
            var doomed = _undo.Where(e => e.Procid == procid && e.Level >= s.Level).OrderByDescending(e => e.Seq).ToList();
            foreach (var e in doomed)
            {
                ApplyUndo(e);
            }

            var gone = new HashSet<UndoEntry>(doomed);
            _undo.RemoveAll(gone.Contains);
            s.Level--;
        }
    }

    /// <summary>
    /// Init, Init2, Term, Term2, RecoveryQuit(Keep attachments) (logredo.cxx ErrLGRIEndAllSessions, ErrLGRIEndEverySession):
    /// every session still open is rolled back in ascending procid order, newest operation first, and all session state
    /// is cleared. Sessions start again with a Begin.
    /// </summary>
    private void EndAllSessions()
    {
        UndoOpenSessions();
        _undo.Clear();
        _sessions.Clear();
    }

    /// <summary>End of log: every session still above level 0 is rolled back (tm.cxx ErrIsamEndSession, redo.md 6.4).</summary>
    private void UndoOpenSessions()
    {
        var open = _sessions.Where(kv => kv.Value.Level > 0).Select(kv => kv.Key).ToHashSet();
        // Sessions end one at a time in ascending procid order, each newest operation first (logredo.cxx
        // ErrLGRIEndEverySession: "the pib list is in monotonically increasing procid order"; tm.cxx ErrIsamEndSession).
        var doomed = _undo.Where(e => open.Contains(e.Procid)).OrderBy(e => e.Procid).ThenByDescending(e => e.Seq).ToList();
        if (Environment.GetEnvironmentVariable("ESE_UNDO_DEBUG") is not null)
        {
            Console.Error.WriteLine($"undo debug: open sessions {string.Join(",", open)}; entries {doomed.Count} of {_undo.Count}");
            foreach (var e in doomed)
            {
                Console.Error.WriteLine($"  {e.Where} procid {e.Procid} level {e.Level} kind {(byte)e.Kind} pgno {e.Pgno} objid {e.Objid} key {Convert.ToHexString(e.Key)} bm {(e.BmData is null ? "-" : Convert.ToHexString(e.BmData))} unknown {e.Unknown}");
            }
        }
        foreach (var e in doomed)
        {
            ApplyUndo(e);
        }

        _undo.RemoveAll(e => doomed.Contains(e));
    }

    /// <summary>
    /// Applies the logical inverse of one versioned operation (redo.md 15.2; ver.cxx ErrVERIUndo*Physical): Insert family
    /// sets fNDDeleted, FlagDelete clears it, Replace family restores the before image. The node is located by its key
    /// in the objid's pages (the logged page may have been split since, redo.md 6.5 pitfall 1).
    /// </summary>
    private PageImage? ApplyUndo(UndoEntry e, uint? pgnoAt = null)
    {
        if (!_undoEnabled)
        {
            return null;
        }

        if (e.Unknown)
        {
            throw new EseUnsupportedLogRecordException(e.Kind, e.Where, "undo needs the UndoInfo record (not implemented)");
        }

        if (e.Kind is not (LrType.Insert or LrType.FlagInsert or LrType.FlagInsertAndReplaceData or LrType.FlagDelete or LrType.Replace or LrType.ReplaceD or LrType.Delta or LrType.Delta64))
        {
            throw new EseUnsupportedLogRecordException(e.Kind, e.Where, "inverse of this operation not implemented");
        }

        // A key can occur twice: a flag-deleted node left by an earlier committed delete and the node the logged operation
        // created. The operation's target state decides: Insert family and Replace family act on a visible node, FlagDelete
        // on a deleted one. Any node with the key is the fallback.
        bool? wantDeleted = e.Kind switch
        {
            LrType.FlagDelete => true,
            LrType.Insert or LrType.FlagInsert or LrType.Replace or LrType.ReplaceD or LrType.Delta or LrType.Delta64 => false,
            _ => null,
        };
        bool Match(PageNode n) => n.Key.AsSpan().SequenceEqual(e.Key) && (e.BmData is null || n.Data.AsSpan().SequenceEqual(e.BmData)) && (wantDeleted is null || n.Flags.HasFlag(NodeFlags.Deleted) == wantDeleted);

        PageImage? page = null;
        int idx = -1;
        uint pgnoTry = pgnoAt ?? e.Pgno;
        if (_overlay.TryGet(pgnoTry, out var direct) && direct is not null && direct.ObjidFdp == e.Objid && direct.Flags.HasFlag(PageFlags.Leaf))
        {
            idx = direct.Nodes.FindIndex(n => Match(n));
            if (idx >= 0)
            {
                page = direct;
            }
        }

        if (page is null)
        {
            foreach (var (_, p) in _overlay.Entries)
            {
                if (p.ObjidFdp != e.Objid || p.Opaque || !p.Flags.HasFlag(PageFlags.Leaf))
                {
                    continue;
                }

                int j = p.Nodes.FindIndex(n => Match(n));
                if (j >= 0)
                {
                    page = p;
                    idx = j;
                    break;
                }
            }
        }

        if (page is null && wantDeleted is not null)
        {
            // Fallback: the node with the key in any state (reported through the debug switch only).
            if (Environment.GetEnvironmentVariable("ESE_UNDO_DEBUG") is not null)
            {
                Console.Error.WriteLine($"  undo {e.Where}: no node in the wanted state, using any node with the key");
            }

            foreach (var (_, p) in _overlay.Entries)
            {
                if (p.ObjidFdp != e.Objid || p.Opaque || !p.Flags.HasFlag(PageFlags.Leaf))
                {
                    continue;
                }

                int j = p.Nodes.FindIndex(n => n.Key.AsSpan().SequenceEqual(e.Key));
                if (j >= 0)
                {
                    page = p;
                    idx = j;
                    break;
                }
            }
        }

        if (page is null)
        {
            throw new EseCorruptException($"undo of {e.Where} (lrtyp {(byte)e.Kind}): node not found in objid {e.Objid}");
        }

        var node = page.Nodes[idx];
        if (Environment.GetEnvironmentVariable("ESE_UNDO_DEBUG") is not null && e.Kind == LrType.Insert)
        {
            Console.Error.WriteLine($"  undo {e.Where} kind 29 -> page {page.Pgno} iline {idx} flags 0x{(byte)node.Flags:X} of {page.Nodes.Count} nodes, dup={page.Nodes.Count(n => n.Key.AsSpan().SequenceEqual(e.Key))}");
        }

        if (e.Kind is LrType.Delta or LrType.Delta64)
        {
            if (e.Offset + e.Width > node.Data.Length)
            {
                throw new EseCorruptException($"undo of {e.Where}: delta offset {e.Offset} beyond node data {node.Data.Length}");
            }

            if (e.Width == 4)
            {
                int v = BinaryPrimitives.ReadInt32LittleEndian(node.Data.AsSpan(e.Offset));
                BinaryPrimitives.WriteInt32LittleEndian(node.Data.AsSpan(e.Offset), unchecked(v + (int)e.InverseDelta));
            }
            else
            {
                long v = BinaryPrimitives.ReadInt64LittleEndian(node.Data.AsSpan(e.Offset));
                BinaryPrimitives.WriteInt64LittleEndian(node.Data.AsSpan(e.Offset), unchecked(v + e.InverseDelta));
            }

            page.Touch();
            ReplayStats.Inc(_stats.Undone, e.Kind);
            return page;
        }

        if (e.Kind is LrType.Replace or LrType.ReplaceD or LrType.FlagInsertAndReplaceData)
        {
            node.Data = e.OldData ?? throw new EseCorruptException($"undo of {e.Where}: no before image");
        }

        if (e.Kind is LrType.Insert or LrType.FlagInsert or LrType.FlagInsertAndReplaceData)
        {
            node.Flags |= NodeFlags.Deleted;
        }
        else if (e.Kind == LrType.FlagDelete)
        {
            node.Flags &= ~NodeFlags.Deleted;
        }

        page.Touch();
        ReplayStats.Inc(_stats.Undone, e.Kind);
        return page;
    }

    private ReplayStats Finish()
    {
        UndoOpenSessions();
        foreach (var (procid, s) in _sessions)
        {
            if (s.Level > 0)
            {
                _stats.OpenSessions.Add((procid, s.Level));
            }

            _stats.OpenMacros += s.Macros.Count;
        }

        _stats.PagesChanged = _overlay.Count;
        return _stats;
    }

    private Session SessionOf(ushort procid)
    {
        if (!_sessions.TryGetValue(procid, out var s))
        {
            s = new Session();
            _sessions[procid] = s;
        }

        return s;
    }

    private void Process(LogRecord rec)
    {
        var d = rec.Data;
        LrType t = rec.Type;
        PageImage.CurrentRecord = $"{rec.Pos} lrtyp {(byte)t}";
        _curPos = rec.Pos;
        ReplayStats.Inc(_stats.Seen, t);

        // A record is never shorter than its structure. A record put together from fragments has the length its first
        // fragment gave, whatever its type, so this is checked before any structure is read from it.
        int fixedPart = LogRecordSize.FixedPart(t);
        if (d.Length < fixedPart)
        {
            throw new EseCorruptException($"log record lrtyp {(byte)t} at {rec.Pos} is {d.Length} bytes, shorter than its fixed part of {fixedPart}");
        }

        switch (t)
        {
            case LrType.Begin: // Begin (LRBEGIN)
            case LrType.Begin0: // Begin0
            case LrType.BeginDT: // BeginDT
            {
                // Begin before the first redone Begin is ignored unless it starts from level 0 (logredo.cxx 7014).
                var begin = new LrBegin(d);
                var s = SessionOf(begin.Trx.Procid);
                if (s.AfterFirstBT || begin.LevelBeginFrom == 0)
                {
                    s.Level = (byte)(begin.LevelBeginFrom + begin.ClevelsToBegin);
                    s.AfterFirstBT = true;
                }

                break;
            }

            case LrType.Commit: // Commit (LRCOMMIT)
            case LrType.Commit0: // Commit0
            {
                var commit = new LrCommit(d);
                var s = SessionOf(commit.Trx.Procid);
                if (!s.AfterFirstBT)
                {
                    break; // logredo.cxx 7087: nothing redone before the first Begin
                }

                if (commit.LevelCommitTo < s.Level)
                {
                    CommitTo(commit.Trx.Procid, commit.LevelCommitTo);
                    s.Level = commit.LevelCommitTo;
                }

                break;
            }

            case LrType.Rollback: // Rollback: levelRollback is a COUNT of levels (logredo.cxx 7161); redo.md 6.4
            {
                var rollback = new LrRollback(d);
                if (SessionOf(rollback.Trx.Procid).AfterFirstBT)
                {
                    RollbackLevels(rollback.Trx.Procid, rollback.LevelRollback);
                }

                break;
            }

            case LrType.Refresh: // Refresh: level 1 once the session is past its first Begin (logredo.cxx 7056)
            {
                var s = SessionOf(new LrTrx(d).Procid);
                if (s.AfterFirstBT)
                {
                    s.Level = 1;
                }

                break;
            }

            case LrType.MacroBegin: // MacroBegin (LRMACROBEGIN; pib.hxx FMacroGoing)
            {
                var macro = new LrMacro(d);
                SessionOf(macro.Trx.Procid).Macros.Add(new Macro { Dbtime = macro.Dbtime });
                break;
            }

            case LrType.MacroCommit: // MacroCommit: the macro with this dbtime is applied (logredo.cxx 12520, ErrLGRIRedoMacroOperation)
            case LrType.MacroAbort: // MacroAbort: the macro with this dbtime is discarded
            {
                var macro = new LrMacro(d);
                var s = SessionOf(macro.Trx.Procid);
                long dbtime = macro.Dbtime;
                int idx = s.Macros.FindLastIndex(m => m.Dbtime == dbtime);
                if (idx >= 0)
                {
                    var m = s.Macros[idx];
                    s.Macros.RemoveAt(idx);
                    if (t == LrType.MacroCommit && s.AfterFirstBT)
                    {
                        ApplyMacro(m.Records);
                    }
                }

                break;
            }

            // Session boundaries: every open session is rolled back and the session state is cleared (logredo.cxx
            // ErrLGRIEndAllSessions via the Init, Term and RecoveryQuit cases, 12575-12700).
            case LrType.Init: case LrType.Init2: case LrType.Term: case LrType.Term2: case LrType.RecoveryQuit: case LrType.RecoveryQuit2: case LrType.RecoveryQuitKeepAttachments:
                EndAllSessions();
                break;

            case LrType.Undo: // Undo (logapi.hxx LRUNDO; ver.cxx VERRedoPhysicalUndo)
                ApplyRedoUndo(rec);
                break;

            case LrType.MacroInfo: // MacroInfo (page list, ignored)
                ReplayStats.Inc(_stats.Ignored, t);
                break;

            case LrType.UndoInfo: // UndoInfo (logapi.hxx LRUNDOINFO; logredo.cxx 3112 fRedoNeeded = fFalse): no page effect; it carries
                // the bookmark of an operation whose page effect was not redone, which the undo of that entry needs (redo.md 6.2)
                AdoptUndoInfoKey(rec);
                ReplayStats.Inc(_stats.Ignored, t);
                break;

            // No page effect on the logical content (LogRecordTable.Classify): creation markers, trace records, padding,
            // database extension (pages beyond EOF read as empty), database version.
            case LrType.RecoveryUndo: case LrType.Trace: case LrType.ShutDownMark: case LrType.ExtendDB: case LrType.NOP2: case LrType.CreateDBFinish: case LrType.SetDbVersion:
                ReplayStats.Inc(_stats.Ignored, t);
                break;

            case LrType.Insert: case LrType.FlagInsert: case LrType.FlagInsertAndReplaceData: case LrType.FlagDelete: case LrType.Replace: case LrType.ReplaceD: case LrType.Delete: case LrType.Delta: case LrType.SetExternalHeader: case LrType.EmptyTree: case LrType.Delta64:
            {
                // Node operations (logredo.cxx ErrLGRICheckRedoCondition, 2896-2905): no redo before the session's first
                // Begin; inside a macro, only records whose dbtime equals the macro's dbtime are buffered (pib.hxx FMacroGoing).
                var page = new LrPage(d);
                var s = SessionOf(page.Procid);
                if (!CheckDbid(rec, page.Dbid) || !s.AfterFirstBT || rec.Pos.CompareTo(_attachPos) <= 0)
                {
                    ReplayStats.Inc(_stats.Ignored, t);
                    break;
                }

                var m = FindMacro(s, page.Dbtime);
                if (m is not null)
                {
                    m.Records.Add(rec);
                    break;
                }

                ApplyNodeOp(rec);
                break;
            }

            case LrType.CreateDB: // CreateDB (logredo.cxx 12727; LRCREATEDB): attaches like AttachDB
            case LrType.AttachDB: // AttachDB (logredo.cxx 12987; LRATTACHDB). Only the attach of THIS database (signDb
                // equal to the database header's) makes its records redoable from here on; another signDb is another database.
            {
                byte dbidA;
                Signature signDb;
                if (t == LrType.CreateDB)
                {
                    var create = new LrCreateDb(d);
                    dbidA = create.Dbid;
                    signDb = create.SignDb;
                }
                else
                {
                    var attach = new LrAttachDb(d);
                    dbidA = attach.Dbid;
                    signDb = attach.SignDb;
                }

                if (signDb == _signDb)
                {
                    _dbid = dbidA;
                    _otherDbids.Remove(dbidA);
                    _detached = false;
                    _attachPos = rec.Pos;
                }
                else
                {
                    _otherDbids.Add(dbidA);
                    if (_dbid == dbidA)
                    {
                        _dbid = null;
                    }
                }

                ReplayStats.Inc(_stats.Ignored, t);
                break;
            }

            case LrType.DetachDB: // DetachDB (logredo.cxx 13097; LRDETACHDB). The database is closed; no page content changes (cached
                // pages are flushed, which the logical image already is). Its records are not redone until the next AttachDB.
                if (new LrDetachDb(d).Dbid == _dbid)
                {
                    _detached = true;
                }

                ReplayStats.Inc(_stats.Ignored, t);
                break;

            // Records of types that only drive callbacks, header fields or file size (logredo.cxx, per type in LogRecordTable).
            case LrType.PagePatchRequest: case LrType.CommitCtx: case LrType.ScanCheck: case LrType.ReAttach: case LrType.ShrinkDB: case LrType.TrimDB: case LrType.ShrinkDB2: case LrType.SignalAttachDb: case LrType.ScanCheck2: case LrType.ShrinkDB3: case LrType.ExtentFreed: case LrType.ExtentFreed2:
                ReplayStats.Inc(_stats.Ignored, t);
                break;

            case LrType.NewPage: // NewPage (redo.md 3.5): redone without a dbtime test
                ApplyNewPage(rec);
                break;

            case LrType.CreateSingleExtentFDP: // CreateSingleExtentFDP (logapi.hxx LRCREATESEFDP; logredo.cxx ErrLGIRedoFDPPage)
                ApplyCreateSEFDP(rec);
                break;

            case LrType.CreateMultipleExtentFDP: // CreateMultipleExtentFDP (logapi.hxx LRCREATEMEFDP; logredo.cxx ErrLGIRedoFDPPage, ME variant)
                ApplyCreateMEFDP(rec);
                break;
            case LrType.ConvertFDP2: // ConvertFDP2 (logapi.hxx LRCONVERTFDP; logredo.cxx ErrLGRIRedoConvertFDP)
                ApplyConvertFDP2(rec);
                break;

            case LrType.Split2: // Split2: buffered in its macro (redo.md 6.3, 7.1)
            case LrType.Merge2: // Merge2: buffered in its macro (redo.md 7.2)
            {
                var page = new LrPage(d);
                var s = SessionOf(page.Procid);
                if (!CheckDbid(rec, page.Dbid) || !s.AfterFirstBT || rec.Pos.CompareTo(_attachPos) <= 0)
                {
                    ReplayStats.Inc(_stats.Ignored, t);
                    break;
                }

                var m = FindMacro(s, page.Dbtime)
                    ?? throw new EseUnsupportedLogRecordException(t, rec.Pos.ToString(),
                        "split or merge outside a macro with the same dbtime (not produced by the engine; refused)");
                m.Records.Add(rec);
                break;
            }

            default:
            {
                // Everything not handled above is classified (LogRecordTable): ignored by design, or refused.
                var (cls, reason) = LogRecordTable.Classify(t);
                if (cls == LrClass.Ignored)
                {
                    ReplayStats.Inc(_stats.Ignored, t);
                    break;
                }

                ReplayStats.Inc(_stats.Unimplemented, t);
                throw new EseUnsupportedLogRecordException(t, rec.Pos.ToString(), reason);
            }
        }
    }

    /// <summary>
    /// Learns which dbid is this database from a log file header's attach list (dbheader.md 2.5): the entry whose signDb equals
    /// the database header's. Other entries are other databases. Existing knowledge is not overridden (AttachDB records are
    /// authoritative for later changes).
    /// </summary>
    private void NoteHeaderAttachments(LogFileHeader h)
    {
        foreach (AttachInfo a in h.Attach)
        {
            if (a.SignDb == _signDb)
            {
                _dbid ??= a.Dbid;
            }
            else if (_dbid != a.Dbid)
            {
                _otherDbids.Add(a.Dbid);
            }
        }
    }

    /// <summary>
    /// Whether the record belongs to this database. A log may carry several databases (one dbid each); records of the others
    /// are skipped, as the engine does for databases it is not recovering. A dbid with no attach information is assumed to be
    /// this database only while nothing at all is known about other databases (single-database log).
    /// </summary>
    private bool CheckDbid(LogRecord rec, byte id)
    {
        if (_dbid is null && !_otherDbids.Contains(id) && _otherDbids.Count == 0)
        {
            _dbid = id;
            Diagnostics.EseLog.ReplayDbidAssumed(_logger);
        }

        if (id == _dbid)
        {
            return !_detached;
        }

        if (_otherDbids.Contains(id))
        {
            Diagnostics.EseLog.ReplayOtherDatabase(_logger);
            return false;
        }

        throw new EseUnsupportedLogRecordException(rec.Type, rec.Pos.ToString(),
            $"record of dbid {id}, which is not this database (dbid {(_dbid?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unknown")}) and has no attach information");
    }

    /// <summary>
    /// A page effect skipped because the page is already newer (FLGNeedRedoCheckDbtimeBefore). Allowed only while the redo is
    /// inside the database's required generation range (FContainsDataFromFutureLogs); beyond it the engine reports a dbtime
    /// mismatch (logredo.cxx 428-440), so the database is newer than its logs.
    /// </summary>
    private void NoteSkipped(LrType t)
    {
        ReplayStats.Inc(_stats.SkippedDbtime, t);
        if (_genMaxRequired != 0 && _curPos.Gen > _genMaxRequired)
        {
            throw new EseCorruptException(
                $"redo at {_curPos}: a page effect of lrtyp {(byte)t} is already on the page, but the log generation is above the database's lGenMaxRequired {_genMaxRequired} (page newer than the log, JET_errDbTimeCorrupted)");
        }
    }

    /// <summary>
    /// UndoInfo (36) after a versioned insert-family or FlagDelete operation whose page effect was skipped: the record's
    /// bookmark is the key the undo needs (LRUNDOINFO, logapi.hxx 829). Matched by procid, rceid and level. Kinds that need
    /// a before image stay unknown and throw if undone.
    /// </summary>
    private void AdoptUndoInfoKey(LogRecord rec)
    {
        var info = new LrUndoInfo(rec.Data);
        ushort procid = info.Node.Page.Procid;
        uint rceid = info.Node.Rceid;
        byte level = info.Node.Page.Level;
        int i = _undo.FindIndex(e => e.Unknown && e.Procid == procid && e.Rceid == rceid && e.Level == level);
        if (i < 0)
        {
            return;
        }

        var e = _undo[i];
        VerOper oper = info.Oper;
        if (e.Kind is LrType.Replace or LrType.ReplaceD && oper == VerOper.Replace)
        {
            e.Key = info.BookmarkKey.ToArray();
            e.BmData = info.CbBookmarkData > 0 ? info.BookmarkData.ToArray() : null;
            e.OldData = info.Data.ToArray();
            e.Unknown = false;
            return;
        }

        if (e.Kind is not (LrType.Insert or LrType.FlagInsert or LrType.FlagDelete))
        {
            return;
        }

        bool operOk = oper switch
        {
            VerOper.Insert => e.Kind is LrType.Insert or LrType.FlagInsert,
            VerOper.FlagDelete => e.Kind == LrType.FlagDelete,
            _ => false,
        };
        if (!operOk)
        {
            throw new EseCorruptException($"redo UndoInfo at {rec.Pos}: oper {(ushort)oper} does not match operation kind {(byte)e.Kind} of {e.Where}");
        }

        e.Key = info.BookmarkKey.ToArray();
        e.BmData = info.CbBookmarkData > 0 ? info.BookmarkData.ToArray() : null;
        e.Unknown = false;
    }

    /// <summary>The open macro of the session with this dbtime, if any (pib.hxx FMacroGoing(dbtime)).</summary>
    private static Macro? FindMacro(Session s, long dbtime)
    {
        for (int i = s.Macros.Count - 1; i >= 0; i--)
        {
            if (s.Macros[i].Dbtime == dbtime)
            {
                return s.Macros[i];
            }
        }

        return null;
    }

    /// <summary>
    /// Redo of Undo (39) (logredo.cxx 3267; ver.cxx VERRedoPhysicalUndo): the RCE with this rceid and level is found in the
    /// session. The inverse is applied only when the page is behind the record (fRedoNeeded); the RCE is removed in either
    /// case. Page dbtime is then set to the record's dbtime.
    /// </summary>
    private void ApplyRedoUndo(LogRecord rec)
    {
        var undo = new LrUndo(rec.Data);
        if (!CheckDbid(rec, undo.Node.Page.Dbid))
        {
            return;
        }

        ushort procid = undo.Node.Page.Procid;
        uint pgno = undo.Node.Page.Pgno;
        long a = undo.Node.Page.Dbtime;
        long b = undo.Node.Page.DbtimeBefore;
        uint rceid = undo.Node.Rceid;
        int cbKey = undo.CbBookmarkKey;
        VerOper oper = undo.Oper;
        byte level = undo.Level;
        var s = SessionOf(procid);
        if (s.Level <= 0)
        {
            ReplayStats.Inc(_stats.Ignored, LrType.Undo);
            return; // logredo.cxx 3276: asserted, no redo
        }

        int at = _undo.FindIndex(e => e.Procid == procid && e.Rceid == rceid && e.Level == level);
        var pg = _overlay.Get(_db, pgno);
        bool redoNeeded = a > pg.Dbtime;
        if (!redoNeeded)
        {
            if (at >= 0)
            {
                _undo.RemoveAt(at);
            }

            NoteSkipped(LrType.Undo);
            return;
        }

        if (pg.Dbtime != b)
        {
            throw new EseCorruptException(
                $"redo Undo at {rec.Pos}: page {pgno} dbtime {unchecked((ulong)pg.Dbtime)} != dbtimeBefore {unchecked((ulong)b)} (record dbtime {unchecked((ulong)a)})");
        }

        if (at < 0)
        {
            throw new EseCorruptException($"redo Undo at {rec.Pos}: no versioned operation with rceid {rceid} level {level} in session {procid}");
        }

        var e = _undo[at];
        if (e.Unknown && e.Kind is LrType.Insert or LrType.FlagInsert or LrType.FlagDelete)
        {
            // The bookmark of the Undo record is the RCE's key (the same bytes the engine's version record holds).
            e.Key = undo.BookmarkKey.ToArray();
            e.Unknown = false;
        }

        bool operMatches = oper switch
        {
            VerOper.Insert => e.Kind is LrType.Insert or LrType.FlagInsert,
            VerOper.Replace => e.Kind is LrType.FlagInsertAndReplaceData or LrType.Replace or LrType.ReplaceD,
            VerOper.FlagDelete => e.Kind == LrType.FlagDelete,
            VerOper.Delta => e.Kind == LrType.Delta,
            VerOper.Delta64 => e.Kind == LrType.Delta64,
            _ => false,
        };
        if (!operMatches)
        {
            throw new EseCorruptException($"redo Undo at {rec.Pos}: oper {(ushort)oper} does not match operation kind {(byte)e.Kind} of {e.Where}");
        }

        if (cbKey != e.Key.Length)
        {
            throw new EseCorruptException($"redo Undo at {rec.Pos}: bookmark key length {cbKey} differs from the operation's key {e.Key.Length} (matched {e.Where} lrtyp {(byte)e.Kind} pgno {e.Pgno})");
        }

        _undo.RemoveAt(at);
        if (!_undoEnabled)
        {
            pg.Dbtime = a;
            pg.Touch();
            return;
        }

        var touched = ApplyUndo(e, pgno);
        if (!ReferenceEquals(touched, pg))
        {
            throw new EseCorruptException($"redo Undo at {rec.Pos}: the node to undo is not on page {pgno} (entry {e.Where} kind {(byte)e.Kind} key {Convert.ToHexString(e.Key)} entry pgno {e.Pgno}; found on page {touched?.Pgno})");
        }

        pg.Dbtime = a;
        pg.Touch();
        ReplayStats.Inc(_stats.Applied, LrType.Undo);
    }

    /// <summary>
    /// One Split2 record of a macro: one level of the split path (redo.md 7.1; logredo.cxx ErrLGRIRedoSplitPath,
    /// ErrLGIRedoSplitStructures; bt.cxx BTIPerformSplit). Levels are logged top-down; Child/Parent link them by page.
    /// </summary>
    private sealed class SplitLevel
    {
        public required LogRecord Rec { get; init; }
        public uint Pgno { get; init; }
        public uint PgnoNew { get; init; }
        public uint PgnoRight { get; init; }
        public long Dbtime { get; init; }
        public long Before { get; init; }
        public long RightBefore { get; init; }
        public uint PgnoParent { get; init; }
        public long ParentBefore { get; init; }
        public uint Objid { get; init; }
        public SplitType SplitType { get; init; }
        public SplitOper SplitOper { get; init; }
        public int IlineOper { get; init; }
        public int IlineSplit { get; init; }
        public int Clines { get; init; }
        public PageFlags FNew { get; init; }
        public PageFlags FSplit { get; init; }
        public byte[] KeyParent { get; init; } = Array.Empty<byte>();
        public PreimageFlags PreimageFlags { get; init; }
        public uint PreimageLen { get; init; }
        public PreimageFlags PreimageFlags2 => PreimageFlags;
        public byte[] Preimage { get; init; } = Array.Empty<byte>();
        public int Child { get; set; } = -1;
        public bool Leaf => FNew.HasFlag(PageFlags.Leaf); // fPageLeaf (cpage.hxx)
    }

    /// <summary>
    /// Macro commit (redo.md 6.3, 7.1). Records that are not part of the split group are applied in log order first. The
    /// group is the Split2 records of the macro plus the leaf operation (a node record with dbtimeBefore -1). Levels are
    /// then redone top-down, as BTIPerformSplit does (bt.cxx 11812): a level without a split inserts its child's separator
    /// and repoints the next node; a level with a split moves its nodes, inserting the operation (leaf: the logged
    /// record; non-leaf: the child's separator with data pgnoSplit) and repointing the child pointer to pgnoNew.
    /// </summary>
    private void ApplyMacro(List<LogRecord> recs)
    {
        var levels = new List<SplitLevel>();
        var merges = new List<MergeLevel>();
        PageNode? leafOp = null;
        LogRecord? leafRec = null;
        LogRecord? leafInsRec = null;
        int leafOpIline = -1;
        var plain = new List<LogRecord>();
        foreach (var r in recs)
        {
            if (r.Type == LrType.Split2)
            {
                levels.Add(MakeLevel(r));
            }
            else if (r.Type == LrType.Merge2)
            {
                merges.Add(MakeMergeLevel(r));
            }
            else if (r.Type is LrType.Insert or LrType.FlagInsert or LrType.FlagInsertAndReplaceData or LrType.FlagDelete or LrType.Replace or LrType.ReplaceD or LrType.Delete or LrType.Delta or LrType.SetExternalHeader or LrType.EmptyTree or LrType.Delta64)
            {
                var page = new LrPage(r.Data);
                if (page.DbtimeBefore == -1L)
                {
                    if (leafOp is not null || leafRec is not null)
                    {
                        throw new EseCorruptException($"redo macro at {r.Pos}: second split operation");
                    }

                    if (r.Type == LrType.Insert)
                    {
                        leafOp = NodeFromInsert(r);
                        leafInsRec = r;
                    }
                    else if (r.Type is LrType.Replace or LrType.FlagInsertAndReplaceData)
                    {
                        leafRec = r; // splitoperReplace (33) and splitoperFlagInsertAndReplaceData (31): the node at ilineOper is replaced in place (logredo.cxx 8945)
                    }
                    else
                    {
                        throw new EseUnsupportedLogRecordException(r.Type, r.Pos.ToString(), "split operation of this type not implemented");
                    }

                    leafOpIline = page.Iline;
                }
                else
                {
                    plain.Add(r);
                }
            }
            else
            {
                // other record types inside a macro (UndoInfo, MacroInfo) have no page effect here
            }
        }

        foreach (var r in plain)
        {
            ApplyNodeOp(r);
        }

        if (merges.Count > 0)
        {
            if (levels.Count > 0 || leafOp is not null || leafRec is not null)
            {
                throw new EseCorruptException($"redo macro at {recs[0].Pos}: merge and split in one macro");
            }

            ApplyMerge(merges);
            return;
        }

        if (levels.Count == 0)
        {
            if (leafOp is not null || leafRec is not null)
            {
                throw new EseCorruptException($"redo macro at {recs[0].Pos}: split operation without its Split2");
            }

            return;
        }

        // Link child levels (the split level whose pgno is another level's pgnoParent).
        for (int i = 0; i < levels.Count; i++)
        {
            for (int j = 0; j < i; j++)
            {
                if (levels[j].Pgno == levels[i].PgnoParent && levels[i].PgnoParent != 0)
                {
                    levels[j].Child = i;
                }
            }
        }

        bool leafApplied = false;
        for (int i = 0; i < levels.Count; i++)
        {
            if (RedoLevel(levels, i, leafOp, leafOpIline, leafRec) && levels[i].Leaf)
            {
                leafApplied = true;
            }
        }

        if (leafInsRec.HasValue && leafOp is not null)
        {
            var lf = levels.Find(x => x.Leaf) ?? throw new EseCorruptException($"redo macro at {recs[0].Pos}: leaf insert without a leaf level");
            // The key is in the record, and an Insert's undo needs no before image: known even when the page was already past.
            _ = leafApplied;
            RecordUndo(leafInsRec.Value, lf.Pgno, lf.Objid, LrType.Insert, leafOp.Key, null, unknown: false, bmData: lf.FNew.HasFlag(PageFlags.NonUniqueKeys) ? leafOp.Data : null);
        }

        ReplayStats.Inc(_stats.Consumed, LrType.Insert);
    }

    private static SplitLevel MakeLevel(LogRecord r)
    {
        var record = new LrSplitNew(r.Data);
        LrSplit split = record.Split;
        return new SplitLevel
        {
            Rec = r,
            Pgno = split.Page.Pgno,
            Dbtime = split.Page.Dbtime,
            Before = split.Page.DbtimeBefore,
            PgnoNew = split.PgnoNew,
            PgnoRight = split.PgnoRight,
            RightBefore = split.DbtimeRightBefore,
            PgnoParent = split.PgnoParent,
            ParentBefore = split.DbtimeParentBefore,
            Objid = split.ObjidFdp,
            SplitType = split.SplitType,
            SplitOper = split.SplitOper,
            IlineOper = split.IlineOper,
            IlineSplit = split.IlineSplit,
            Clines = split.Clines,
            FNew = split.NewPageFlags,
            FSplit = split.SplitPageFlags,
            KeyParent = record.KeyParent.ToArray(),
            PreimageFlags = record.Flags,
            PreimageLen = record.CbPageBeforeImage,

            // The before image of the split page (logredo.cxx ErrLGRIRedoInitializeSplit).
            Preimage = record.CbPageBeforeImage == 0 ? Array.Empty<byte>() : record.PageBeforeImage.ToArray(),
        };
    }

    /// <summary>
    /// Decodes a page before-image (logredo.cxx ErrLGIDecompressPreimage): flags 0x2 = Xpress-scheme stored value (the
    /// reader's EseCompression, compression.md 2.1); flags 0x1 = dehydrated page, rehydrated as cpage.cxx RehydratePage
    /// (the tag array moves to the end of the full page; the data stays at the front; free space grows).
    /// </summary>
    private byte[] DecodePreimage(SplitLevel L) => DecodePreimageBytes(L.PreimageFlags, L.Preimage, $"redo Split2 at {L.Rec.Pos}");

    /// <summary>Byte-level preimage decode shared by Split2 and Merge2 (LRSPLITNEW / LRMERGENEW flags, same 0x1/0x2 bits).</summary>
    private byte[] DecodePreimageBytes(PreimageFlags preimageFlags, byte[] preimage, string where)
    {
        byte[] data = preimage;
        Diagnostics.EseLog.ReplayPreimageDecoded(_logger, (uint)preimageFlags & 0x3);
        if (preimageFlags.HasFlag(PreimageFlags.Xpress))
        {
            data = EseCompression.Decompress(data);
        }

        int cbPage = _db.CbPage;
        if (preimageFlags.HasFlag(PreimageFlags.Dehydrated))
        {
            int cb = data.Length;
            int tagBytes = Tag.Size * new PageHeader(data).ItagMicFree;
            if (tagBytes <= 0 || tagBytes > cb || cb > cbPage)
            {
                throw new EseCorruptException($"{where}: dehydrated preimage size {cb} with tag array {tagBytes}");
            }

            var full = new byte[cbPage];
            data.AsSpan(0, cb - tagBytes).CopyTo(full);
            data.AsSpan(cb - tagBytes, tagBytes).CopyTo(full.AsSpan(cbPage - tagBytes));
            data = full;
        }

        if (data.Length != cbPage)
        {
            throw new EseCorruptException($"{where}: preimage decodes to {data.Length} bytes, page size {cbPage}");
        }

        return data;
    }

    /// <summary>FBTISplitPageBeforeImageRequired (btsplit.hxx 250-290): Vertical always; Right unless the only moved node is the inserted one; Append never.</summary>
    private static bool PreimageRequired(SplitLevel L) => L.SplitType switch
    {
        SplitType.Append => false,
        SplitType.Right => !(L.SplitOper == SplitOper.Insert && L.IlineSplit == L.IlineOper && L.IlineSplit == L.Clines - 1),
        _ => true,
    };

    private static PageNode NodeFromInsert(LogRecord r)
    {
        var insert = new LrInsert(r.Data);
        return new PageNode
        {
            Key = insert.KeyToArray(),
            Data = insert.Data.ToArray(),
            Flags = insert.Node.Page.Flags.HasFlag(LrPageFlags.Versioned) ? NodeFlags.Version : 0,
        };
    }

    /// <summary>Key order of the B-tree (memcmp, then length; btree.md key comparison).</summary>
    private static int CompareKeys(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        int n = Math.Min(a.Length, b.Length);
        for (int i = 0; i < n; i++)
        {
            if (a[i] != b[i])
            {
                return a[i] < b[i] ? -1 : 1;
            }
        }

        return a.Length.CompareTo(b.Length);
    }

    private static byte[] PgnoBytes(uint pgno) => BitConverter.GetBytes(pgno);

    /// <summary>Redo of one split level (BTIPerformSplit body for that level). See ApplyMacro.</summary>
    /// <summary>Redoes one split level. Returns true when the level's pages were changed (the leaf result feeds the undo list).</summary>
    private bool RedoLevel(List<SplitLevel> levels, int idx, PageNode? leafOp, int leafOpIline, LogRecord? leafRec)
    {
        var L = levels[idx];
        if (L.PgnoNew == 0)
        {
            RedoParentPointer(levels, L);
            return false;
        }

        var src = _overlay.Get(_db, L.Pgno);
        var dest = _overlay.Get(_db, L.PgnoNew);
        bool needSrc = L.Dbtime > src.Dbtime;
        bool needDest = L.Dbtime > dest.Dbtime;

        if (needSrc && src.Opaque)
        {
            // A tree split of a space-tree page whose content is not reproduced (SPEC_GAPS.md, RESULTS.md section 10): refuse rather than split stale nodes.
            throw new EseCorruptException($"redo Split2 at {L.Rec.Pos}: split page {L.Pgno} is an opaque space page");
        }

        // Split page already past the record while the new page is not: the page before-image restores the split page
        // before the redo (logredo.cxx ErrLGRIRedoInitializeSplit, ErrReplacePageImage).
        if (!needSrc && needDest && L.Preimage.Length > 0)
        {
            var img = PageImage.FromBytes(L.Pgno, _db.CbPage, DecodePreimage(L));

            src.Nodes.Clear();
            src.Nodes.AddRange(img.Nodes);
            src.Flags = img.Flags;
            src.ObjidFdp = img.ObjidFdp;
            src.PgnoPrev = img.PgnoPrev;
            src.PgnoNext = img.PgnoNext;
            src.ExternalHeader = img.ExternalHeader;
            src.CtagReserved = img.CtagReserved;
            src.Dbtime = L.Before; // ErrReplacePageImage: csr.RestoreDbtime(dbtimeBefore); the image header carries the record dbtime (logredo.cxx 107-200)
            src.Touch();
            ReplayStats.Inc(_stats.PreimageUsed, LrType.Split2);
            needSrc = true;
        }

        if (!needSrc && L.Leaf && leafRec.HasValue)
        {
            // The page already holds the replace: its before image is not in the log here (UndoInfo, redo.md 6.2).
            RecordUndo(leafRec.Value, L.Pgno, L.Objid, leafRec.Value.Type, null, null, unknown: true);
        }

        if (needSrc)
        {
            if (src.Dbtime != L.Before)
            {
                throw new EseCorruptException(
                    $"redo Split2 at {L.Rec.Pos}: split page {L.Pgno} dbtime {unchecked((ulong)src.Dbtime)} != dbtimeBefore {unchecked((ulong)L.Before)}; preimage needed (not implemented)");
            }

            // Operation of this level (splitoper: 0 none, 1 insert; 2 replace and 3 flag-insert-and-replace not implemented).
            PageNode? oper = null;
            if (L.SplitOper == SplitOper.Insert)
            {
                if (L.Leaf)
                {
                    oper = leafOp ?? throw new EseCorruptException($"redo Split2 at {L.Rec.Pos}: leaf operation record missing");
                    if (leafOpIline != L.IlineOper)
                    {
                        throw new EseCorruptException($"redo Split2 at {L.Rec.Pos}: operation iline {leafOpIline} differs from ilineOper {L.IlineOper}");
                    }
                }
                else
                {
                    if (L.Child < 0)
                    {
                        throw new EseCorruptException($"redo Split2 at {L.Rec.Pos}: non-leaf insert without child split");
                    }

                    var child = levels[L.Child];
                    oper = new PageNode { Key = child.KeyParent, Data = PgnoBytes(child.Pgno), Flags = 0 };
                }
            }
            else if (L.SplitOper == SplitOper.Replace)
            {
                // splitoperReplace (logredo.cxx ErrLGRIRedoSplit replace branch): the node at ilineOper keeps its key and
                // takes the logged after image (Replace, 33); the node count does not change.
                if (!L.Leaf || !leafRec.HasValue || leafRec.Value.Type != LrType.Replace)
                {
                    throw new EseCorruptException($"redo Split2 at {L.Rec.Pos}: replace split without a leaf Replace record");
                }

                if (leafOpIline != L.IlineOper || L.IlineOper >= src.Nodes.Count)
                {
                    throw new EseCorruptException($"redo Split2 at {L.Rec.Pos}: replace iline {leafOpIline} differs from ilineOper {L.IlineOper} or outside {src.Nodes.Count} nodes");
                }

                var old = src.Nodes[L.IlineOper];
                oper = new PageNode { Key = old.Key, Data = ReplaceData(leafRec.Value), Flags = old.Flags };
                RecordUndo(leafRec.Value, L.Pgno, L.Objid, LrType.Replace, old.Key, (byte[])old.Data.Clone(), unknown: false);
            }
            else if (L.SplitOper == SplitOper.FlagInsertAndReplaceData)
            {
                // splitoperFlagInsertAndReplaceData: the deleted node at ilineOper takes the logged key and data, loses fNDDeleted,
                // the node count does not change (same shape as FlagInsertAndReplaceData, node op case 31).
                if (!L.Leaf || !leafRec.HasValue || leafRec.Value.Type != LrType.FlagInsertAndReplaceData)
                {
                    throw new EseCorruptException($"redo Split2 at {L.Rec.Pos}: flag-insert-and-replace split without a leaf FlagInsertAndReplaceData record");
                }

                if (leafOpIline != L.IlineOper || L.IlineOper >= src.Nodes.Count)
                {
                    throw new EseCorruptException($"redo Split2 at {L.Rec.Pos}: flag-insert-and-replace iline {leafOpIline} differs from ilineOper {L.IlineOper} or outside {src.Nodes.Count} nodes");
                }

                var logged = new LrFlagInsertAndReplaceData(leafRec.Value.Data);
                var old = src.Nodes[L.IlineOper];
                if (!old.Flags.HasFlag(NodeFlags.Deleted) || !old.Key.AsSpan().SequenceEqual(logged.Key))
                {
                    throw new EseCorruptException($"redo Split2 at {L.Rec.Pos}: flag-insert-and-replace target node is not the deleted node with the logged key");
                }

                bool versioned31 = logged.Node.Page.Flags.HasFlag(LrPageFlags.Versioned);
                oper = new PageNode { Key = old.Key, Data = logged.Data.ToArray(), Flags = (old.Flags & ~NodeFlags.Deleted) | (versioned31 ? NodeFlags.Version : 0) };
                if (versioned31)
                {
                    RecordUndo(leafRec.Value, L.Pgno, L.Objid, LrType.FlagInsertAndReplaceData, old.Key, (byte[])old.Data.Clone(), unknown: false);
                }
            }
            else if (L.SplitOper != SplitOper.None)
            {
                throw new EseUnsupportedLogRecordException(LrType.Split2, L.Rec.Pos.ToString(),  $"splitoper {(byte)L.SplitOper} not implemented");
            }

            var combined = new List<PageNode>(src.Nodes);
            if (oper is not null && L.SplitOper is SplitOper.Replace or SplitOper.FlagInsertAndReplaceData)
            {
                combined[L.IlineOper] = oper;
            }
            else if (oper is not null)
            {
                if (L.IlineOper > combined.Count)
                {
                    throw new EseCorruptException($"redo Split2 at {L.Rec.Pos}: ilineOper {L.IlineOper} beyond {combined.Count} nodes");
                }

                combined.Insert(L.IlineOper, oper);
            }

            if (combined.Count != L.Clines)
            {
                throw new EseCorruptException($"redo Split2 at {L.Rec.Pos}: page {L.Pgno} has {combined.Count} nodes after the operation, record says {L.Clines}");
            }

            // Child pointer of the next level, now at ilineOper + 1 (bt.cxx BTIInsertPgnoNew).
            if (L.Child >= 0 && levels[L.Child].PgnoNew != 0 && L.IlineOper + 1 < combined.Count)
            {
                combined[L.IlineOper + 1] = new PageNode { Key = combined[L.IlineOper + 1].Key, Data = PgnoBytes(levels[L.Child].PgnoNew), Flags = combined[L.IlineOper + 1].Flags };
            }

            bool vertical = L.SplitType == SplitType.Vertical;
            List<PageNode> leftNodes, rightNodes;
            if (vertical)
            {
                if (L.IlineSplit != 0)
                {
                    throw new EseCorruptException($"redo Split2 at {L.Rec.Pos}: Vertical split with ilineSplit {L.IlineSplit}");
                }

                leftNodes = new List<PageNode> { new PageNode { Key = Array.Empty<byte>(), Data = PgnoBytes(L.PgnoNew), Flags = 0 } };
                rightNodes = combined;
            }
            else
            {
                if (L.IlineSplit <= 0 || L.IlineSplit > combined.Count)
                {
                    throw new EseCorruptException($"redo Split2 at {L.Rec.Pos}: ilineSplit {L.IlineSplit} outside {combined.Count} nodes");
                }

                leftNodes = combined.GetRange(0, L.IlineSplit);
                rightNodes = combined.GetRange(L.IlineSplit, combined.Count - L.IlineSplit);
            }

            if (needDest)
            {
                dest.Nodes.Clear();
                dest.Nodes.AddRange(rightNodes);
                dest.Opaque = false; // the new page is initialized from the record
                dest.Flags = L.FNew;
                dest.ObjidFdp = L.Objid;
                dest.ExternalHeader = Array.Empty<byte>();
                dest.CtagReserved = 1;
                if (L.Leaf && !vertical)
                {
                    dest.PgnoPrev = L.Pgno;
                    dest.PgnoNext = L.PgnoRight; // BTISplitFixSiblings: new.next = right sibling or null
                }
                else
                {
                    dest.PgnoPrev = 0;
                    dest.PgnoNext = 0;
                }

                dest.Dbtime = L.Dbtime;
                dest.Touch();
            }
            else
            {
                NoteSkipped(LrType.Split2);
            }

            src.Nodes.Clear();
            src.Nodes.AddRange(leftNodes);
            src.Flags = L.FSplit;
            if (L.Leaf && !vertical)
            {
                src.PgnoNext = L.PgnoNew;
            }

            src.Dbtime = L.Dbtime;
            src.Touch();
        }
        else if (needDest)
        {
            // Split page already past the record, new page behind it. A before-image is needed unless the new page holds
            // only the operation (FBTISplitPageBeforeImageRequired false, btsplit.hxx 250-290; logredo.cxx ~7725-7760).
            if (PreimageRequired(L))
            {
                throw new EseCorruptException(
                    $"redo Split2 at {L.Rec.Pos}: split page {L.Pgno} is past the record but new page {L.PgnoNew} is not, and the record has no before image");
            }

            if (L.SplitOper != SplitOper.Insert || L.IlineSplit != L.IlineOper || L.Clines - 1 != L.IlineOper)
            {
                throw new EseCorruptException($"redo Split2 at {L.Rec.Pos}: new-page-only redo with ilineSplit {L.IlineSplit}, ilineOper {L.IlineOper}, clines {L.Clines}");
            }

            PageNode oper;
            if (L.Leaf)
            {
                oper = leafOp ?? throw new EseCorruptException($"redo Split2 at {L.Rec.Pos}: leaf operation record missing");
            }
            else
            {
                var child = levels[L.Child];
                oper = new PageNode { Key = child.KeyParent, Data = PgnoBytes(child.Pgno), Flags = 0 };
            }

            dest.Nodes.Clear();
            dest.Nodes.Add(oper);
            dest.Opaque = false;
            dest.Flags = L.FNew;
            dest.ObjidFdp = L.Objid;
            dest.ExternalHeader = Array.Empty<byte>();
            dest.CtagReserved = 1;
            dest.PgnoPrev = L.Leaf ? L.Pgno : 0;
            dest.PgnoNext = L.Leaf ? L.PgnoRight : 0;
            dest.Dbtime = L.Dbtime;
            dest.Touch();
            ReplayStats.Inc(_stats.NewPageOnly, LrType.Split2);
        }
        else
        {
            NoteSkipped(LrType.Split2);
        }

        if (L.Leaf && L.PgnoRight != 0)
        {
            var right = _overlay.Get(_db, L.PgnoRight);
            if (L.Dbtime > right.Dbtime)
            {
                if (L.RightBefore != right.Dbtime)
                {
                    throw new EseCorruptException($"redo Split2 at {L.Rec.Pos}: right page {L.PgnoRight} dbtime {unchecked((ulong)right.Dbtime)} != {unchecked((ulong)L.RightBefore)}");
                }

                right.PgnoPrev = L.PgnoNew;
                right.Dbtime = L.Dbtime;
                right.Touch();
            }
        }

        ReplayStats.Inc(_stats.Applied, LrType.Split2);
        return needSrc || needDest;
    }

    /// <summary>
    /// A level without a split (pgnoNew 0) whose child split: the child's separator is inserted before the node that points
    /// to pgnoSplit, and that node is repointed to pgnoNew (bt.cxx BTIInsertPgnoNewAndSetPgnoSplit).
    /// </summary>
    private void RedoParentPointer(List<SplitLevel> levels, SplitLevel L)
    {
        if (L.Child < 0)
        {
            throw new EseCorruptException($"redo Split2 (parent level) at {L.Rec.Pos}: no child split");
        }

        var child = levels[L.Child];
        var p = _overlay.Get(_db, L.Pgno);
        if (L.Dbtime <= p.Dbtime)
        {
            NoteSkipped(LrType.Split2);
            return;
        }

        if (p.Dbtime != L.Before)
        {
            throw new EseCorruptException($"redo Split2 (parent level) at {L.Rec.Pos}: page {L.Pgno} dbtime {unchecked((ulong)p.Dbtime)} != dbtimeBefore {unchecked((ulong)L.Before)}");
        }

        // A zero-sized key is the rightmost (infinite) key of an internal page (bt.cxx BTIPerformSplit: root pointer).
        int j = p.Nodes.FindIndex(n => n.Key.Length == 0 || CompareKeys(n.Key, child.KeyParent) > 0);
        if (j < 0 || BinaryPrimitives.ReadUInt32LittleEndian(p.Nodes[j].Data) != child.Pgno)
        {
            throw new EseCorruptException($"redo Split2 (parent level) at {L.Rec.Pos}: no pointer to {child.Pgno} at the separator position");
        }

        p.Nodes.Insert(j, new PageNode { Key = child.KeyParent, Data = PgnoBytes(child.Pgno), Flags = 0 });
        p.Nodes[j + 1].Data = PgnoBytes(child.PgnoNew);
        p.Dbtime = L.Dbtime;
        p.Touch();
        ReplayStats.Inc(_stats.Applied, LrType.Split2);
    }


    /// <summary>
    /// One Merge2 record of a macro (<see cref="LrMergeNew"/>), with its trailing parts copied. The record's length must be
    /// its fixed part, separator key and before image exactly. Levels are logged top-down; the last record is the leaf
    /// (logredo.cxx ErrLGIRedoMergePath).
    /// </summary>
    private sealed class MergeLevel
    {
        public required LogRecord Rec { get; init; }
        public uint Pgno { get; init; }
        public long Dbtime { get; init; }
        public long Before { get; init; }
        public uint PgnoRight { get; init; }
        public long RightBefore { get; init; }
        public uint PgnoLeft { get; init; }
        public long LeftBefore { get; init; }
        public uint PgnoParent { get; init; }
        public long ParentBefore { get; init; }
        public int Iline { get; init; }
        public int IlineMerge { get; init; }
        public LrMergeFlags MFlags { get; init; }
        public MergeType MergeType { get; init; }
        public PreimageFlags NewFlags { get; init; }
        public byte[] Preimage { get; init; } = Array.Empty<byte>();
        /// <summary>kdfParentSep (LRMERGE2 key after the 0x60 header, cbKeyParentSep @0x56): the parent key of a KeyChange.</summary>
        public byte[] KeyParent { get; init; } = Array.Empty<byte>();
    }

    private static MergeLevel MakeMergeLevel(LogRecord r)
    {
        var record = new LrMergeNew(r.Data);
        LrMerge merge = record.Merge;
        if (r.Data.Length != record.Length)
        {
            throw new EseCorruptException($"redo Merge2 at {r.Pos}: record length {r.Data.Length} != 0x60 + cbKeyParentSep {merge.CbKeyParentSep} + cbPageBeforeImage {record.CbPageBeforeImage}");
        }

        return new MergeLevel
        {
            Rec = r,
            Pgno = merge.Page.Pgno,
            Dbtime = merge.Page.Dbtime,
            Before = merge.Page.DbtimeBefore,
            PgnoRight = merge.PgnoRight,
            RightBefore = merge.DbtimeRightBefore,
            PgnoLeft = merge.PgnoLeft,
            LeftBefore = merge.DbtimeLeftBefore,
            PgnoParent = merge.PgnoParent,
            ParentBefore = merge.DbtimeParentBefore,
            Iline = merge.Page.Iline,
            IlineMerge = merge.IlineMerge,
            MFlags = merge.Flags,
            MergeType = merge.MergeType,
            NewFlags = record.Flags,
            Preimage = record.PageBeforeImage.ToArray(),
            KeyParent = record.KeyParentSep.ToArray(),
        };
    }

    /// <summary>
    /// Merge2 redo (logredo.cxx ErrLGRIRedoMerge, ErrLGRIRedoInitializeMerge, ErrLGIRedoMergeUpgradeLatches,
    /// LGIRedoMergeUpdateDbtime; bt.cxx BTIPerformMerge, BTIPerformOneMerge, BTIMergeMoveNodes, BTIMergeFixSiblings,
    /// NDEmptyPage). Each page is redone only when its own dbtime is behind the record (FLGNeedRedoCheckDbtimeBefore).
    /// Parent levels run top-down. Supported: leaf EmptyPage (1), FullRight (2), FullLeft (5) with flags 0x4 (EmptyPage);
    /// parent DeleteNode (0x2), or KeyChange|DeleteNode (0x3) for FullLeft. Anything else throws.
    /// </summary>
    private void ApplyMerge(List<MergeLevel> lv)
    {
        var leaf = lv[^1];
        for (int i = 0; i < lv.Count - 1; i++)
        {
            if (lv[i].MergeType != MergeType.None)
            {
                throw new EseCorruptException($"redo Merge2 at {lv[i].Rec.Pos}: parent-level merge record has merge type {(byte)lv[i].MergeType}");
            }
        }

        Diagnostics.EseLog.ReplayMerge2(_logger, (byte)leaf.MergeType);

        // Partial merges (PartialRight 3, PartialLeft 6): nodes from ilineMerge (right) or up to it (left) move to the sibling; the source
        // keeps the rest and is not emptied; the leaf carries no flags (0x0; the key change is in the parent) and there is no sibling fix-up (bt.cxx 16266-16300, 17089,
        // 16977-17027; btsplit.hxx 19-24).
        bool partial = leaf.MergeType is MergeType.PartialRight or MergeType.PartialLeft;
        if (leaf.MergeType is not (MergeType.EmptyPage or MergeType.FullRight or MergeType.PartialRight or MergeType.FullLeft or MergeType.PartialLeft))
        {
            throw new EseUnsupportedLogRecordException(LrType.Merge2, leaf.Rec.Pos.ToString(),  $"merge type {(byte)leaf.MergeType} not implemented (empty tree, page move)");
        }

        if (leaf.MFlags != (partial ? 0 : LrMergeFlags.EmptyPage))
        {
            throw new EseUnsupportedLogRecordException(LrType.Merge2, leaf.Rec.Pos.ToString(),  $"leaf flags 0x{(byte)leaf.MFlags:X} not implemented for merge type {(byte)leaf.MergeType}");
        }

        long D = leaf.Dbtime;

        // Parent levels, top-down (BTIPerformOneMerge for non-leaf). The parent's dbtimeBefore is the child's dbtimeParentBefore.
        for (int i = 0; i < lv.Count - 1; i++)
        {
            var P = lv[i];
            var child = lv[i + 1];
            if (P.Dbtime != D)
            {
                throw new EseCorruptException($"redo Merge2 at {P.Rec.Pos}: level dbtime {unchecked((ulong)P.Dbtime)} differs from leaf dbtime {unchecked((ulong)D)}");
            }

            if (P.Pgno != child.PgnoParent)
            {
                throw new EseCorruptException($"redo Merge2 at {child.Rec.Pos}: parent {child.PgnoParent} differs from logged level page {P.Pgno}");
            }

            bool keyChange = P.MFlags == (LrMergeFlags.KeyChange | LrMergeFlags.DeleteNode);
            // KeyChange only (0x1, BTIPerformOneMerge "else if fKeyChange"): the pointer's key becomes the separator. Asserted
            // not to occur for FullLeft; implemented here for EmptyPage, FullRight and PartialLeft (the key moves to iline-1).
            bool keyOnly = P.MFlags == LrMergeFlags.KeyChange && leaf.MergeType is MergeType.EmptyPage or MergeType.FullRight or MergeType.PartialRight or MergeType.PartialLeft;
            // EmptyPage parent (0x4, BTIPerformOneMerge "else Assert(fEmptyPage)"): the page is freed as a whole; no node is
            // deleted at this level. Its pointer is removed by the grandparent's DeleteNode.
            bool emptyPage = P.MFlags == LrMergeFlags.EmptyPage && leaf.MergeType == MergeType.EmptyPage;
            if (!(P.MFlags == LrMergeFlags.DeleteNode || (keyChange && leaf.MergeType == MergeType.FullLeft) || keyOnly || emptyPage))
            {
                throw new EseUnsupportedLogRecordException(LrType.Merge2, P.Rec.Pos.ToString(),  $"parent flags 0x{P.MFlags:X} with merge type {(byte)leaf.MergeType} not implemented");
            }

            var pg = _overlay.Get(_db, P.Pgno);
            if (pg.Opaque)
            {
                throw new EseCorruptException($"redo Merge2 at {P.Rec.Pos}: parent page {P.Pgno} is an opaque space page");
            }

            if (!(D > pg.Dbtime))
            {
                NoteSkipped(LrType.Merge2);
                continue;
            }

            if (pg.Dbtime != child.ParentBefore)
            {
                throw new EseCorruptException($"redo Merge2 at {P.Rec.Pos}: page {P.Pgno} dbtime {unchecked((ulong)pg.Dbtime)} != dbtimeBefore {unchecked((ulong)child.ParentBefore)}");
            }

            if (P.Iline < 0 || P.Iline >= pg.Nodes.Count)
            {
                throw new EseCorruptException($"redo Merge2 at {P.Rec.Pos}: iline {P.Iline} outside page {P.Pgno} ({pg.Nodes.Count} nodes)");
            }

            if (BinaryPrimitives.ReadUInt32LittleEndian(pg.Nodes[P.Iline].Data) != child.Pgno)
            {
                throw new EseCorruptException($"redo Merge2 at {P.Rec.Pos}: node {P.Iline} of page {P.Pgno} does not point to {child.Pgno}");
            }

            if (emptyPage)
            {
                pg.Nodes.Clear();
            }
            else if (keyChange)
            {
                // BTIPerformOneMerge, FullLeft with DeleteNode and KeyChange: the pointer to the merged page takes the left page;
                // the node before it is deleted (the second approach in the source comment).
                if (P.Iline == 0)
                {
                    throw new EseCorruptException($"redo Merge2 at {P.Rec.Pos}: FullLeft parent pointer at iline 0");
                }

                pg.Nodes[P.Iline].Data = PgnoBytes(leaf.PgnoLeft);
                pg.Nodes.RemoveAt(P.Iline - 1);
            }
            else if (keyOnly)
            {
                // BTIChangeKeyOfPagePointer (bt.cxx 16461): the pointer node is deleted and reinserted with the separator key
                // and the same child pointer, at the same position (PartialLeft: the node before the pointer).
                int idx = leaf.MergeType == MergeType.PartialLeft ? P.Iline - 1 : P.Iline;
                if (idx < 0)
                {
                    throw new EseCorruptException($"redo Merge2 at {P.Rec.Pos}: PartialLeft key change at iline {idx}");
                }

                pg.Nodes[idx] = new PageNode { Key = leaf.KeyParent, Data = pg.Nodes[idx].Data, Flags = 0 };
            }
            else
            {
                // FBTINullKeyedLastNode: a null-keyed last node is deleted and the new last node takes a null key (EmptyPage only).
                bool nullKeyed = pg.Nodes[P.Iline].Key.Length == 0;
                pg.Nodes.RemoveAt(P.Iline);
                if (nullKeyed)
                {
                    if (leaf.MergeType != MergeType.EmptyPage || P.Iline != pg.Nodes.Count || P.Iline == 0)
                    {
                        throw new EseCorruptException($"redo Merge2 at {P.Rec.Pos}: null-keyed last node deleted in a non-EmptyPage merge or not at the end");
                    }

                    var last = pg.Nodes[P.Iline - 1];
                    pg.Nodes[P.Iline - 1] = new PageNode { Key = Array.Empty<byte>(), Data = last.Data, Flags = last.Flags };
                }
            }

            pg.Dbtime = D;
            pg.Touch();
            ReplayStats.Inc(_stats.Applied, LrType.Merge2);
        }

        // Leaf level. Decide every page's redo need first: a dbtime update to one page must not hide the need on another.
        var S = _overlay.Get(_db, leaf.Pgno);
        if (S.Opaque)
        {
            throw new EseCorruptException($"redo Merge2 at {leaf.Rec.Pos}: source page {leaf.Pgno} is an opaque space page");
        }

        bool needS = D > S.Dbtime;

        PageImage? dest = null;
        bool needDest = false;
        if (leaf.MergeType is MergeType.FullRight or MergeType.PartialRight or MergeType.FullLeft or MergeType.PartialLeft)
        {
            uint pgDest = leaf.MergeType is MergeType.FullRight or MergeType.PartialRight ? leaf.PgnoRight : leaf.PgnoLeft;
            if (pgDest == 0)
            {
                throw new EseCorruptException($"redo Merge2 at {leaf.Rec.Pos}: merge type {(byte)leaf.MergeType} without a destination page");
            }

            dest = _overlay.Get(_db, pgDest);
            if (dest.Opaque)
            {
                throw new EseCorruptException($"redo Merge2 at {leaf.Rec.Pos}: destination page {pgDest} is an opaque space page");
            }

            needDest = D > dest.Dbtime;
            if (needDest && dest.Dbtime != (leaf.MergeType is MergeType.FullRight or MergeType.PartialRight ? leaf.RightBefore : leaf.LeftBefore))
            {
                throw new EseCorruptException($"redo Merge2 at {leaf.Rec.Pos}: destination {pgDest} dbtime {unchecked((ulong)dest.Dbtime)} != dbtimeBefore");
            }
        }

        PageImage? left = null;
        PageImage? right = null;
        bool needLeft = false;
        bool needRight = false;
        if (leaf.PgnoLeft != 0)
        {
            left = _overlay.Get(_db, leaf.PgnoLeft);
            needLeft = D > left.Dbtime;
            if (needLeft && left.Dbtime != leaf.LeftBefore)
            {
                throw new EseCorruptException($"redo Merge2 at {leaf.Rec.Pos}: left sibling {leaf.PgnoLeft} dbtime {unchecked((ulong)left.Dbtime)} != dbtimeBefore");
            }
        }

        if (leaf.PgnoRight != 0)
        {
            right = _overlay.Get(_db, leaf.PgnoRight);
            needRight = D > right.Dbtime;
            if (needRight && right.Dbtime != leaf.RightBefore)
            {
                throw new EseCorruptException($"redo Merge2 at {leaf.Rec.Pos}: right sibling {leaf.PgnoRight} dbtime {unchecked((ulong)right.Dbtime)} != dbtimeBefore");
            }
        }

        // The source page content is needed for the moves: when the destination needs redo but the source is already past
        // the record, the source before-image restores it (ErrLGRIRedoInitializeMerge, ErrReplacePageImage).
        if (!needS && needDest)
        {
            if (leaf.Preimage.Length == 0)
            {
                throw new EseCorruptException($"redo Merge2 at {leaf.Rec.Pos}: source page {leaf.Pgno} is past the record, destination is not, and the record has no before image");
            }

            var img = PageImage.FromBytes(leaf.Pgno, _db.CbPage, DecodePreimageBytes(leaf.NewFlags, leaf.Preimage, $"redo Merge2 at {leaf.Rec.Pos}"));
            S.Nodes.Clear();
            S.Nodes.AddRange(img.Nodes);
            S.Flags = img.Flags;
            S.ObjidFdp = img.ObjidFdp;
            S.PgnoPrev = img.PgnoPrev;
            S.PgnoNext = img.PgnoNext;
            S.ExternalHeader = img.ExternalHeader;
            S.CtagReserved = img.CtagReserved;
            S.Dbtime = leaf.Before; // ErrReplacePageImage: RestoreDbtime(dbtimeBefore)
            needS = true;
            ReplayStats.Inc(_stats.PreimageUsed, LrType.Merge2);
        }

        // BTIMergeMoveNodes: nodes from ilineMerge are moved to the front (right merge) or end (left merge) of the destination.
        // Flag-deleted nodes are not moved (no active version in recovery).
        if (needDest)
        {
            if (dest is null || !needS)
            {
                throw new EseCorruptException($"redo Merge2 at {leaf.Rec.Pos}: destination redo without source content");
            }

            if (leaf.MergeType is MergeType.FullRight or MergeType.PartialRight)
            {
                if (leaf.IlineMerge > S.Nodes.Count)
                {
                    throw new EseCorruptException($"redo Merge2 at {leaf.Rec.Pos}: ilineMerge {leaf.IlineMerge} beyond {S.Nodes.Count} nodes");
                }

                var moved = S.Nodes.Skip(leaf.IlineMerge).Where(n => !n.Flags.HasFlag(NodeFlags.Deleted)).ToList();
                dest.Nodes.InsertRange(0, moved);
            }
            else
            {
                if (leaf.IlineMerge + 1 > S.Nodes.Count)
                {
                    throw new EseCorruptException($"redo Merge2 at {leaf.Rec.Pos}: ilineMerge {leaf.IlineMerge} beyond {S.Nodes.Count} nodes");
                }

                var moved = S.Nodes.Take(leaf.IlineMerge + 1).Where(n => !n.Flags.HasFlag(NodeFlags.Deleted)).ToList();
                dest.Nodes.AddRange(moved);
            }

            dest.Dbtime = D;
            dest.Touch();
            ReplayStats.Inc(_stats.Applied, LrType.Merge2);
        }

        // BTIMergeFixSiblings (not a partial merge): left.next = pgnoRight, right.prev = pgnoLeft, for siblings that need redo.
        if (!partial && left is not null && needLeft)
        {
            left.PgnoNext = leaf.PgnoRight;
            left.Dbtime = D;
            left.Touch();
        }

        if (!partial && right is not null && needRight)
        {
            right.PgnoPrev = leaf.PgnoLeft;
            right.Dbtime = D;
            right.Touch();
        }

        // Partial merge: the sibling that is not the destination keeps its content and pointers (no fix-up), but its dbtime
        // becomes the merge's dbtime (log example (31,199,0x93): PartialLeft, right sibling 113, before 70240, later
        // Delete at (31,199,0x54B) requires dbtime 70665).
        if (partial)
        {
            var other = leaf.MergeType == MergeType.PartialRight ? left : right;
            bool otherNeed = leaf.MergeType == MergeType.PartialRight ? needLeft : needRight;
            if (other is not null && otherNeed)
            {
                other.Dbtime = D;
                other.Touch();
            }
        }

        // NDEmptyPage on the merged page (MergeEmptyPage flag 0x4): nodes removed, fPageEmpty (cpage.hxx 0x0008).
        if (needS && partial)
        {
            // Partial merge: the moved range is removed from the source (BTIMergeDeleteFlagDeletedNodes: PartialRight deletes
            // iline >= ilineMerge, PartialLeft iline <= ilineMerge; flag-deleted nodes in the range go with it).
            if (leaf.IlineMerge >= S.Nodes.Count)
            {
                throw new EseCorruptException($"redo Merge2 at {leaf.Rec.Pos}: ilineMerge {leaf.IlineMerge} beyond {S.Nodes.Count} nodes");
            }

            if (leaf.MergeType == MergeType.PartialRight)
            {
                S.Nodes.RemoveRange(leaf.IlineMerge, S.Nodes.Count - leaf.IlineMerge);
            }
            else
            {
                S.Nodes.RemoveRange(0, leaf.IlineMerge + 1);
            }

            S.Dbtime = D;
            S.Touch();
            ReplayStats.Inc(_stats.Applied, LrType.Merge2);
        }
        else if (needS)
        {
            S.Nodes.Clear();
            S.Flags |= PageFlags.Empty;
            S.Dbtime = D;
            S.Touch();
            ReplayStats.Inc(_stats.Applied, LrType.Merge2);
        }

        ReplayStats.Inc(_stats.Consumed, LrType.Merge2);
    }

    /// <summary>Common node-operation path (redo.md 5.1): dbtime rule (3.3), then the page effect.</summary>
    /// <summary>
    /// EmptyTree (48): the listed tree pages are emptied (NDEmptyPage) and the root's single node is deleted (NDSetEmptyTree).
    /// Each page changes only when it is behind the record (logredo.cxx 2943-3015, 3785-3796; node.hxx 590). Space pages are
    /// refused. The page list is <see cref="EmptyPage"/> entries (EMPTYPAGE, btsplit.hxx 447).
    /// </summary>
    private void ApplyEmptyTree(LogRecord rec)
    {
        var tree = new LrEmptyTree(rec.Data);
        uint pgnoRoot = tree.Node.Page.Pgno;
        long a = tree.Node.Page.Dbtime;
        long b = tree.Node.Page.DbtimeBefore;
        int cb = tree.CbEmptyPageList;
        if (cb % EmptyPage.Size != 0 || tree.Length > rec.Data.Length)
        {
            throw new EseCorruptException($"redo EmptyTree at {rec.Pos}: page list length {cb} does not fit the record");
        }

        for (int i = 0; i < tree.Count; i++)
        {
            EmptyPage empty = tree.GetPage(i);
            long dbBefore = empty.DbtimeBefore;
            uint pgno = empty.Pgno;
            var p = _overlay.Get(_db, pgno);
            if (p.Opaque)
            {
                throw new EseUnsupportedLogRecordException(LrType.EmptyTree, rec.Pos.ToString(), $"freed page {pgno} is an opaque space page");
            }

            if (a > p.Dbtime)
            {
                if (p.Dbtime != dbBefore)
                {
                    throw new EseCorruptException($"redo EmptyTree at {rec.Pos}: freed page {pgno} dbtime {unchecked((ulong)p.Dbtime)} != dbtimeBefore {unchecked((ulong)dbBefore)}");
                }

                p.Nodes.Clear();
                p.Dbtime = a;
                p.Touch();
            }
        }

        var root = _overlay.Get(_db, pgnoRoot);
        if (root.Opaque)
        {
            throw new EseUnsupportedLogRecordException(LrType.EmptyTree, rec.Pos.ToString(), $"root {pgnoRoot} is an opaque space page");
        }

        if (a > root.Dbtime)
        {
            if (root.Dbtime != b)
            {
                throw new EseCorruptException($"redo EmptyTree at {rec.Pos}: root {pgnoRoot} dbtime {unchecked((ulong)root.Dbtime)} != dbtimeBefore {unchecked((ulong)b)}");
            }

            if (root.Nodes.Count != 1)
            {
                throw new EseCorruptException($"redo EmptyTree at {rec.Pos}: root {pgnoRoot} has {root.Nodes.Count} nodes, expected 1");
            }

            root.Nodes.Clear();
            root.Dbtime = a;
            root.Touch();
        }

        ReplayStats.Inc(_stats.Applied, LrType.EmptyTree);
    }

    private void ApplyNodeOp(LogRecord rec)
    {
        var d = rec.Data;
        var page = new LrPage(d);
        LrType t = page.Lrtyp;
        if (t == LrType.EmptyTree)
        {
            ApplyEmptyTree(rec);
            return;
        }

        uint pgno = page.Pgno;
        long a = page.Dbtime;
        long b = page.DbtimeBefore;
        int iline = page.Iline;
        bool versioned = page.Flags.HasFlag(LrPageFlags.Versioned);
        var pg = _overlay.Get(_db, pgno);

        if (a <= pg.Dbtime)
        {
            NoteSkipped(t);
            if (versioned && t == LrType.Insert)
            {
                // The page already holds the inserted node. Its undo (set fNDDeleted by key) needs only the key, which is in
                // the record (prefix then suffix, as the redo of Insert reads them).
                var insert = new LrInsert(d);
                byte[] key = insert.KeyToArray();
                RecordUndo(rec, pgno, pg.ObjidFdp, t, key, null, unknown: false, bmData: pg.Flags.HasFlag(PageFlags.NonUniqueKeys) ? insert.Data.ToArray() : null);
            }
            else if (versioned && t == LrType.FlagInsert)
            {
                // FlagInsert (LRFLAGINSERT): its undo needs only the key.
                var flagInsert = new LrFlagInsert(d);
                byte[] key = flagInsert.Key.ToArray();
                RecordUndo(rec, pgno, pg.ObjidFdp, t, key, null, unknown: false, bmData: pg.Flags.HasFlag(PageFlags.NonUniqueKeys) ? flagInsert.Data.ToArray() : null);
            }
            else if (versioned && t == LrType.Delta)
            {
                var delta = new LrDelta32(d);
                RecordUndo(rec, pgno, pg.ObjidFdp, t, delta.BookmarkKey.ToArray(), null, unknown: false,
                    inverseDelta: -(long)delta.Delta, offset: delta.CbOffset, width: 4);
            }
            else if (versioned && t == LrType.Delta64)
            {
                var delta = new LrDelta64(d);
                RecordUndo(rec, pgno, pg.ObjidFdp, t, delta.BookmarkKey.ToArray(), null, unknown: false,
                    inverseDelta: unchecked(-delta.Delta), offset: delta.CbOffset, width: 8);
            }
            else if (versioned && t is LrType.FlagInsert or LrType.FlagInsertAndReplaceData or LrType.FlagDelete or LrType.Replace or LrType.ReplaceD or LrType.Delete or LrType.Delta or LrType.Delta64)
            {
                // The page already has the operation (UndoInfo case, redo.md 6.2): the before image is not in the log here.
                RecordUndo(rec, pgno, pg.ObjidFdp, t, null, null, unknown: true);
            }

            return;
        }

        if (pg.Dbtime != b)
        {
            throw new EseCorruptException(
                $"redo lrtyp {(byte)t} at {rec.Pos}: page {pgno} dbtime {unchecked((ulong)pg.Dbtime)} != dbtimeBefore {unchecked((ulong)b)} (record dbtime {unchecked((ulong)a)})");
        }

        if (pg.Opaque)
        {
            // Declared deviation (SPEC_GAPS.md Phase 2, RESULTS.md): space-tree pages created by ConvertFDP2 or
            // CreateMultipleExtentFDP are not reproduced. Only a space-operation record (LRPAGE flags 0x08) may touch
            // them; a tree operation on such a page would mean it is a data, index, LV or catalog page and is refused.
            if (!page.Flags.HasFlag(LrPageFlags.Space))
            {
                throw new EseCorruptException(
                    $"redo lrtyp {(byte)t} at {rec.Pos}: opaque page {pgno} (not reproduced) touched by a tree operation without the space flag");
            }

            pg.Dbtime = a;
            pg.Touch();
            ReplayStats.Inc(_stats.SpaceOnly, t);
            return;
        }

        // Before image of the node for the undo entry (Replace family, FlagInsertAndReplaceData).
        byte[]? undoOld = versioned && t is LrType.FlagInsertAndReplaceData or LrType.Replace or LrType.ReplaceD && iline < pg.Nodes.Count ? (byte[])pg.Nodes[iline].Data.Clone() : null;

        switch (t)
        {
            case LrType.Insert: // Insert (LRINSERT): the key is the prefix, then the suffix
            {
                var insert = new LrInsert(d);
                byte[] key = insert.KeyToArray();
                byte[] data = insert.Data.ToArray();
                if (iline > pg.Nodes.Count)
                {
                    throw new EseCorruptException($"redo Insert at {rec.Pos}: iline {iline} > node count {pg.Nodes.Count}");
                }

                pg.Nodes.Insert(iline, new PageNode { Key = key, Data = data, Flags = versioned ? NodeFlags.Version : 0 });
                break;
            }

            case LrType.FlagInsert: // FlagInsert (logredo.cxx 3348; ErrNDFlagInsert): the deleted node with this key becomes visible again
            {
                var n = Node(pg, iline, rec);
                ReadOnlySpan<byte> key = new LrFlagInsert(d).Key;
                if (!n.Flags.HasFlag(NodeFlags.Deleted))
                {
                    throw new EseCorruptException($"redo FlagInsert at {rec.Pos}: node is not deleted");
                }

                if (!n.Key.AsSpan().SequenceEqual(key))
                {
                    throw new EseCorruptException($"redo FlagInsert at {rec.Pos}: key mismatch");
                }

                // fNDDeleted cleared; fNDVersion is set when versioned and never cleared here (node.cxx ErrNDReplace ORs it).
                n.Flags &= ~NodeFlags.Deleted;
                if (versioned)
                {
                    n.Flags |= NodeFlags.Version;
                }

                break;
            }

            case LrType.FlagDelete: // FlagDelete: set fNDDeleted (and fNDVersion when versioned), no bytes move (redo.md 5.2)
            {
                var n = Node(pg, iline, rec);
                n.Flags |= NodeFlags.Deleted;
                if (versioned)
                {
                    n.Flags |= NodeFlags.Version;
                }

                break;
            }

            case LrType.Delete: // Delete: physical removal
                Node(pg, iline, rec);
                pg.Nodes.RemoveAt(iline);
                break;

            case LrType.Replace: // Replace (LRREPLACE): the trailing part is the after image
            {
                var replace = new LrReplace(d);
                Node(pg, iline, rec).Data = replace.Data.ToArray();
                break;
            }

            case LrType.ReplaceD: // ReplaceD (LRREPLACE): the trailing part is a diff stream, the new length is cbNewData (redo.md 5.4, logrecords.md 6.1)
            {
                var replace = new LrReplace(d);
                var n = Node(pg, iline, rec);
                n.Data = ReplayDiff.Apply(n.Data, replace.Data, replace.Flags.HasFlag(LrReplaceFlags.Diff2), replace.CbNewData);
                break;
            }

            case LrType.FlagInsertAndReplaceData: // FlagInsertAndReplaceData: the node must be deleted and have the logged key (redo.md 5.2)
            {
                var logged = new LrFlagInsertAndReplaceData(d);
                var n = Node(pg, iline, rec);
                if (!n.Flags.HasFlag(NodeFlags.Deleted))
                {
                    throw new EseCorruptException($"redo FlagInsertAndReplaceData at {rec.Pos}: node is not deleted");
                }

                if (!n.Key.AsSpan().SequenceEqual(logged.Key))
                {
                    throw new EseCorruptException($"redo FlagInsertAndReplaceData at {rec.Pos}: key mismatch");
                }

                n.Data = logged.Data.ToArray();
                n.Flags = (n.Flags & ~NodeFlags.Deleted) | (versioned ? NodeFlags.Version : 0);
                break;
            }

            case LrType.Delta: // Delta (LONG): signed delta added to the 4-byte integer at cbOffset (redo.md 5.2)
            {
                var logged = new LrDelta32(d);
                int delta = logged.Delta;
                int off = logged.CbOffset;
                var n = Node(pg, iline, rec);
                if (off + 4 > n.Data.Length)
                {
                    throw new EseCorruptException($"redo Delta at {rec.Pos}: offset {off} beyond node data {n.Data.Length}");
                }

                int v = BinaryPrimitives.ReadInt32LittleEndian(n.Data.AsSpan(off));
                BinaryPrimitives.WriteInt32LittleEndian(n.Data.AsSpan(off), unchecked(v + delta));
                break;
            }

            case LrType.Delta64: // Delta64 (LONGLONG)
            {
                var logged = new LrDelta64(d);
                long delta = logged.Delta;
                int off = logged.CbOffset;
                var n = Node(pg, iline, rec);
                if (off + 8 > n.Data.Length)
                {
                    throw new EseCorruptException($"redo Delta64 at {rec.Pos}: offset {off} beyond node data {n.Data.Length}");
                }

                long v = BinaryPrimitives.ReadInt64LittleEndian(n.Data.AsSpan(off));
                BinaryPrimitives.WriteInt64LittleEndian(n.Data.AsSpan(off), unchecked(v + delta));
                break;
            }

            case LrType.SetExternalHeader: // SetExternalHeader (LRSETEXTERNALHEADER): the new content of tag 0
                pg.ExternalHeader = new LrSetExternalHeader(d).Data.ToArray();
                break;

            default:
                throw new EseUnsupportedLogRecordException(t, rec.Pos.ToString(), "node operation not implemented");
        }

        if (versioned)
        {
            if (t == LrType.FlagInsert)
            {
                // FlagInsert: the undo (operInsert) needs the record's key; FlagInsert does not move nodes.
                var flagInsert = new LrFlagInsert(d);
                byte[] key = flagInsert.Key.ToArray();
                RecordUndo(rec, pgno, pg.ObjidFdp, t, key, null, unknown: false, bmData: pg.Flags.HasFlag(PageFlags.NonUniqueKeys) ? flagInsert.Data.ToArray() : null);
            }
            else if (t is LrType.Insert or LrType.FlagInsertAndReplaceData or LrType.FlagDelete or LrType.Replace or LrType.ReplaceD && iline < pg.Nodes.Count)
            {
                RecordUndo(rec, pgno, pg.ObjidFdp, t, pg.Nodes[iline].Key, undoOld, unknown: false, bmData: t is LrType.Insert or LrType.FlagDelete && pg.Flags.HasFlag(PageFlags.NonUniqueKeys) ? (byte[])pg.Nodes[iline].Data.Clone() : null);
            }
            else if (t == LrType.Delta && iline < pg.Nodes.Count)
            {
                // Delta (LONG): inverse adds -delta at cbOffset (redo.md 15.2; ver.cxx ErrVERIUndoDeltaPhysical).
                var logged = new LrDelta32(d);
                RecordUndo(rec, pgno, pg.ObjidFdp, t, pg.Nodes[iline].Key, null, unknown: false, inverseDelta: -(long)logged.Delta, offset: logged.CbOffset, width: 4);
            }
            else if (t == LrType.Delta64 && iline < pg.Nodes.Count)
            {
                var logged = new LrDelta64(d);
                RecordUndo(rec, pgno, pg.ObjidFdp, t, pg.Nodes[iline].Key, null, unknown: false, inverseDelta: unchecked(-logged.Delta), offset: logged.CbOffset, width: 8);
            }
            else if (t != LrType.Delete)
            {
                // Anything else versioned: no inverse modelled. A Delete (35) writes no version record (redo.md 15.2), so
                // nothing is recorded for it.
                RecordUndo(rec, pgno, pg.ObjidFdp, t, null, null, unknown: true);
            }
        }

        pg.Dbtime = a;
        pg.Touch();
        ReplayStats.Inc(_stats.Applied, t);
    }

    /// <summary>After image of a Replace (33) record (same as the node-op path).</summary>
    private static byte[] ReplaceData(LogRecord r) => new LrReplace(r.Data).Data.ToArray();

    private static PageNode Node(PageImage pg, int iline, LogRecord rec)
    {
        if (iline < 0 || iline >= pg.Nodes.Count)
        {
            throw new EseCorruptException($"redo at {rec.Pos}: iline {iline} outside page {pg.Pgno} ({pg.Nodes.Count} nodes)");
        }

        return pg.Nodes[iline];
    }

    /// <summary>NewPage (logrecords.md 4.2): pre-initialized page (redo.md 3.5).</summary>
    private void ApplyNewPage(LogRecord rec)
    {
        var newPage = new LrNewPage(rec.Data);
        if (!CheckDbid(rec, newPage.Dbid))
        {
            return;
        }

        uint pgno = newPage.Pgno;
        uint objid = newPage.Objid;
        long a = newPage.DbtimeAfter;
        var pg = _overlay.Get(_db, pgno);
        if (a <= pg.Dbtime)
        {
            NoteSkipped(LrType.NewPage);
            return;
        }

        pg.Nodes.Clear();
        pg.ExternalHeader = Array.Empty<byte>();
        pg.CtagReserved = 1;
        pg.ObjidFdp = objid;
        pg.Flags = PageFlags.PreInit; // fPagePreInit (redo.md 3.5)
        pg.Opaque = false; // the page is initialized from the record: its content is fully known again (a reused space-tree page)
        pg.PgnoPrev = 0;
        pg.PgnoNext = 0;
        pg.Dbtime = a;
        pg.Touch();
        ReplayStats.Inc(_stats.Applied, LrType.NewPage);
    }

    /// <summary>
    /// ConvertFDP2 (type 58, LRCONVERTFDP): root page of the FDP (pgnoFDP) takes the record dbtime if it is behind
    /// (logredo.cxx FLGNeedRedoCheckDbtimeBefore); the OE and AE space roots are created empty with objid and the
    /// record dbtime (ErrLGRIAccessNewPage). Space-map content is not reproduced.
    /// </summary>
    private void ApplyConvertFDP2(LogRecord rec)
    {
        LrConvertFdpObsolete convert = new LrConvertFdp(rec.Data).Convert;
        if (!CheckDbid(rec, convert.Page.Dbid))
        {
            return;
        }

        uint pgnoFdp = convert.Page.Pgno;
        long a = convert.Page.Dbtime;
        long b = convert.Page.DbtimeBefore;
        uint objid = convert.ObjidFdp;
        uint pgnoOe = convert.PgnoOe;
        uint pgnoAe = convert.PgnoAe;

        var root = _overlay.Get(_db, pgnoFdp);
        if (a > root.Dbtime)
        {
            if (root.Dbtime != b)
            {
                throw new EseCorruptException($"redo ConvertFDP2 at {rec.Pos}: root {pgnoFdp} dbtime {unchecked((ulong)root.Dbtime)} != dbtimeBefore {unchecked((ulong)b)}");
            }

            root.Dbtime = a;
            // SPIConvertUpdateFDP (space.cxx 3736): the root's external header becomes the multiple-extent SPACE_HEADER built
            // from the record (logredo.cxx 6800-6835): cpgPrimary, pgnoFDPParent, non-unique when the LR flag says so,
            // pgnoOE = pgnoSecondaryFirst. The root page's own flags are unchanged.
            root.ExternalHeader = SpaceHeader(convert.CpgPrimary, convert.PgnoFdpParent,
                multiple: true, unique: convert.Page.Flags.HasFlag(LrPageFlags.Unique), convert.PgnoSecondaryFirst);
            root.Touch();
        }
        else
        {
            NoteSkipped(LrType.ConvertFDP2);
        }

        foreach (uint pg in new[] { pgnoOe, pgnoAe })
        {
            var img = _overlay.Get(_db, pg);
            if (a <= img.Dbtime)
            {
                continue; // the disk image is already newer: complete, real content, stays a normal page
            }

            img.Opaque = true; // cleared by this record: the space-tree content is not reproduced
            img.Nodes.Clear();
            img.ExternalHeader = Array.Empty<byte>();
            img.CtagReserved = 1;
            img.ObjidFdp = objid;
            img.PgnoPrev = 0;
            img.PgnoNext = 0;
            img.Dbtime = a;
            img.Touch();
        }

        ReplayStats.Inc(_stats.Applied, LrType.ConvertFDP2);
    }

    /// <summary>
    /// CreateMultipleExtentFDP (type 24, <see cref="LrCreateMeFdp"/>). Root page as in CreateSingleExtentFDP; the OE and AE
    /// root pages are space-tree pages created empty (their content is not reproduced: Opaque).
    /// </summary>
    private void ApplyCreateMEFDP(LogRecord rec)
    {
        var create = new LrCreateMeFdp(rec.Data);
        if (!CheckDbid(rec, create.Page.Dbid))
        {
            return;
        }

        uint pgno = create.Page.Pgno;
        long a = create.Page.Dbtime;
        uint objid = create.ObjidFdp;
        uint pgnoOe = create.PgnoOe;
        uint pgnoAe = create.PgnoAe;
        PageFlags fPageFlags = create.PageFlags;
        var pg = _overlay.Get(_db, pgno);
        if (a > pg.Dbtime)
        {
            pg.Nodes.Clear();
            pg.ExternalHeader = SpaceHeader(create.CpgPrimary, create.PgnoFdpParent, multiple: true, unique: create.Page.Flags.HasFlag(LrPageFlags.Unique), pgnoOe); // ErrLGIRedoFDPPage ME: SPIInitPgnoFDP
            pg.CtagReserved = 1;
            pg.ObjidFdp = objid;
            pg.Flags = fPageFlags | PageFlags.Root | PageFlags.Leaf | PageFlags.NewRecordFormat; // ConsumePreInitPage: flags | Root | Leaf (logredo.cxx 6624) | NewRecordFormat, PreInit cleared (cpage.cxx 2215)
            pg.Opaque = false; // the root is initialized from the record (a reused space-tree page)
            pg.PgnoPrev = 0;
            pg.PgnoNext = 0;
            pg.Dbtime = a;
            pg.Touch();
        }
        else
        {
            NoteSkipped(LrType.CreateMultipleExtentFDP);
        }

        foreach (uint p in new[] { pgnoOe, pgnoAe })
        {
            var img = _overlay.Get(_db, p);
            if (a > img.Dbtime)
            {
                img.Opaque = true; // cleared here, content not reproduced (a newer disk image is complete and stays real)
                img.Nodes.Clear();
                img.ExternalHeader = Array.Empty<byte>();
                img.CtagReserved = 1;
                img.ObjidFdp = objid;
                img.PgnoPrev = 0;
                img.PgnoNext = 0;
                img.Dbtime = a;
                img.Touch();
            }
        }

        ReplayStats.Inc(_stats.Applied, LrType.CreateMultipleExtentFDP);
    }

    /// <summary>
    /// CreateSingleExtentFDP (type 25, <see cref="LrCreateSeFdp"/>).
    /// Source: logredo.cxx ErrLGIRedoFDPPage (redo only when the page dbtime is below the record's; ErrSPICreateSingle
    /// sets objid and page flags on an empty root; the page then takes the record dbtime). Space-map external header
    /// content is not reproduced (not logical row content).
    /// </summary>
    private void ApplyCreateSEFDP(LogRecord rec)
    {
        var create = new LrCreateSeFdp(rec.Data);
        if (!CheckDbid(rec, create.Page.Dbid))
        {
            return;
        }

        uint pgno = create.Page.Pgno;
        long a = create.Page.Dbtime;
        uint objid = create.ObjidFdp;
        PageFlags fPageFlags = create.PageFlags;
        var pg = _overlay.Get(_db, pgno);
        if (a <= pg.Dbtime)
        {
            NoteSkipped(LrType.CreateSingleExtentFDP);
            return;
        }

        pg.Nodes.Clear();
        // ErrSPICreateSingle (space.cxx 3200-3280): single-extent header, pages 1..cpgPrimary-1 available (all bits when the
        // primary extent is larger than cpgSmallSpaceAvailMost = 32).
        // A count outside 0..32 (a negative one included: CPG is signed) sets every bit, as before the field was read signed.
        int cpgPrimary = create.CpgPrimary;
        uint avail = cpgPrimary is < 0 or > 32 ? 0xFFFFFFFFu : (cpgPrimary == 0 ? 0u : (uint)((1UL << (cpgPrimary - 1)) - 1));
        pg.ExternalHeader = SpaceHeader(cpgPrimary, create.PgnoFdpParent, multiple: false, unique: create.Page.Flags.HasFlag(LrPageFlags.Unique), avail);
        pg.CtagReserved = 1;
        pg.ObjidFdp = objid;
        pg.Flags = fPageFlags | PageFlags.Root | PageFlags.Leaf | PageFlags.NewRecordFormat; // ConsumePreInitPage: flags | Root | Leaf (logredo.cxx 6624) | NewRecordFormat, PreInit cleared (cpage.cxx 2215)
        pg.Opaque = false; // the root is initialized from the record (a reused space-tree page)
        pg.PgnoPrev = 0;
        pg.PgnoNext = 0;
        pg.Dbtime = a;
        pg.Touch();
        ReplayStats.Inc(_stats.Applied, LrType.CreateSingleExtentFDP);
    }

    /// <summary>
    /// The 16-byte SPACE_HEADER (space.hxx 32-65): cpgPrimary, pgnoParent, flags (fSPHMultipleExtent, fSPHNonUnique; space.hxx:26-27),
    /// and rgbitAvail (single extent) or pgnoOE (multiple extent). This is a root page's tag 0.
    /// </summary>
    private static byte[] SpaceHeader(int cpgPrimary, uint pgnoParent, bool multiple, bool unique, uint rgbitOrPgnoOe)
    {
        var b = new byte[16];
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(0), cpgPrimary);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), pgnoParent);
        b[8] = (byte)((multiple ? SpaceHeaderFlags.MultipleExtent : 0) | (unique ? 0 : SpaceHeaderFlags.NonUnique));
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(12), rgbitOrPgnoOe);
        return b;
    }
}