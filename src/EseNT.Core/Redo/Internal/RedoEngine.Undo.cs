using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using EseNT.Core.Diagnostics.Internal;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using EseNT.Core.Log;
using EseNT.Core.Log.Records;

namespace EseNT.Core.Redo.Internal;

internal sealed partial class RedoEngine
{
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
        public required LgPos Where { get; init; }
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
            Where = rec.Pos,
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
        _undoPages = null;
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
        if (doomed.Count > 0)
        {
            _logger.ReplayOpenSessionsUndone(doomed.Count, open.Count);
        }

        _undoPages = null;
        foreach (var e in doomed)
        {
            ApplyUndo(e);
        }

        _undo.RemoveAll(e => open.Contains(e.Procid));
    }

    /// <summary>
    /// The leaf pages of each objid in the overlay, in overlay order; built when an undo first needs it. Undoing changes
    /// nodes only, never which pages a tree has, so it stays valid for one run of undos and is dropped before the next.
    /// </summary>
    private Dictionary<uint, List<PageImage>>? _undoPages;

    /// <summary>
    /// Finds a node among the overlay's leaf pages of the entry's tree: the one with its key (and bookmark data, when the
    /// entry has it) and, unless <paramref name="wantDeleted"/> is null, that fNDDeleted state.
    /// </summary>
    private bool TryFindNode(UndoEntry e, bool? wantDeleted, [NotNullWhen(true)] out PageImage? page, out int index)
    {
        if (_undoPages is null)
        {
            _undoPages = [];
            foreach (var (_, p) in _overlay.Entries)
            {
                if (p.Opaque || !p.Flags.HasFlag(PageFlags.Leaf))
                {
                    continue;
                }

                if (!_undoPages.TryGetValue(p.ObjidFdp, out List<PageImage>? pages))
                {
                    _undoPages[p.ObjidFdp] = pages = [];
                }

                pages.Add(p);
            }
        }

        if (_undoPages.TryGetValue(e.Objid, out List<PageImage>? candidates))
        {
            foreach (PageImage p in candidates)
            {
                index = IndexOfNode(p, e, wantDeleted);
                if (index >= 0)
                {
                    page = p;
                    return true;
                }
            }
        }

        page = null;
        index = -1;
        return false;
    }

    private static int IndexOfNode(PageImage page, UndoEntry e, bool? wantDeleted)
    {
        List<PageNode> nodes = page.Nodes;

        // Nodes are in key order: a page whose key range does not hold the key needs no search.
        if (nodes.Count == 0
            || nodes[0].Key.AsSpan().SequenceCompareTo(e.Key) > 0
            || nodes[^1].Key.AsSpan().SequenceCompareTo(e.Key) < 0)
        {
            return -1;
        }

        for (int i = 0; i < nodes.Count; i++)
        {
            PageNode n = nodes[i];
            if (n.Key.AsSpan().SequenceEqual(e.Key)
                && (e.BmData is null || n.Data.AsSpan().SequenceEqual(e.BmData))
                && (wantDeleted is null || n.Flags.HasFlag(NodeFlags.Deleted) == wantDeleted))
            {
                return i;
            }
        }

        return -1;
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
            throw new EseUnsupportedLogRecordException(e.Kind, e.Where.ToString(), "undo needs the UndoInfo record (not implemented)");
        }

        if (e.Kind is not (LrType.Insert or LrType.FlagInsert or LrType.FlagInsertAndReplaceData or LrType.FlagDelete or LrType.Replace or LrType.ReplaceD or LrType.Delta or LrType.Delta64))
        {
            throw new EseUnsupportedLogRecordException(e.Kind, e.Where.ToString(), "inverse of this operation not implemented");
        }

        // A key can occur twice: a flag-deleted node left by an earlier committed delete and the node the logged operation
        // created. The operation's target state decides: Insert family and Replace family act on a visible node, FlagDelete
        // on a deleted one. A node with the same bookmark in the other state is the fallback.
        bool? wantDeleted = e.Kind switch
        {
            LrType.FlagDelete => true,
            LrType.Insert or LrType.FlagInsert or LrType.Replace or LrType.ReplaceD or LrType.Delta or LrType.Delta64 => false,
            _ => null,
        };

        PageImage? page = null;
        int idx = -1;
        if (_overlay.TryGet(pgnoAt ?? e.Pgno, out var direct) && direct is not null && direct.ObjidFdp == e.Objid && direct.Flags.HasFlag(PageFlags.Leaf))
        {
            idx = IndexOfNode(direct, e, wantDeleted);
            page = idx >= 0 ? direct : null;
        }

        if (page is null && !TryFindNode(e, wantDeleted, out page, out idx))
        {
            if (wantDeleted is null || !TryFindNode(e, wantDeleted: null, out page, out idx))
            {
                throw new EseCorruptException($"undo of {e.Where} (lrtyp {(byte)e.Kind}): node not found in objid {e.Objid}");
            }

            _logger.ReplayUndoOtherState(e.Where, e.Objid);
        }

        _logger.ReplayOperationUndone(e.Where, e.Kind, page.Pgno, idx);
        var node = page.Nodes[idx];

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

            Touch(page);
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

        Touch(page);
        ReplayStats.Inc(_stats.Undone, e.Kind);
        return page;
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
            Touch(pg);
            return;
        }

        _undoPages = null;
        var touched = ApplyUndo(e, pgno);
        if (!ReferenceEquals(touched, pg))
        {
            throw new EseCorruptException($"redo Undo at {rec.Pos}: the node to undo is not on page {pgno} (entry {e.Where} kind {(byte)e.Kind} entry pgno {e.Pgno}; found on page {touched?.Pgno})");
        }

        pg.Dbtime = a;
        Touch(pg);
        ReplayStats.Inc(_stats.Applied, LrType.Undo);
    }
}
