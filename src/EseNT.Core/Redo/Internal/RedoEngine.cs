using EseNT.Core.Diagnostics.Internal;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using EseNT.Core.Headers;
using EseNT.Core.Log;
using EseNT.Core.Log.Internal;
using EseNT.Core.Log.Records;
using EseNT.Core.Storage;
using Microsoft.Extensions.Logging;

namespace EseNT.Core.Redo.Internal;

/// <summary>
/// Redo of the logs after the checkpoint over the read-only file (redo.md 3-5, 7) and undo of uncommitted sessions
/// (redo.md 6.4-6.5, 15.2). Pages are changed in the overlay only; nothing is written to any file.
/// </summary>
internal sealed partial class RedoEngine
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

    /// <summary>Position and type of the record being replayed; the last one while the open sessions are undone.</summary>
    private LgPos _curPos;
    private LrType _curType;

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

    /// <summary>Notes that the record being replayed changed <paramref name="page"/>.</summary>
    private void Touch(PageImage page) => page.Touch(_curPos, _curType);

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
        _curPos = rec.Pos;
        _curType = t;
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
            _logger.ReplayDbidAssumed(id);
        }

        if (id == _dbid)
        {
            return !_detached;
        }

        if (_otherDbids.Contains(id))
        {
            _logger.ReplayOtherDatabase(rec.Pos, id);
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
}
