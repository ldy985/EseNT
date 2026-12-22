using System.Buffers.Binary;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using EseNT.Core.Log;
using EseNT.Core.Log.Records;

namespace EseNT.Core.Redo.Internal;

internal sealed partial class RedoEngine
{
    /// <summary>
    /// EmptyTree (48): the listed tree pages are emptied and marked empty (NDEmptyPage); the root loses its single node and becomes
    /// a leaf (NDSetEmptyTree).
    /// Each page changes only when it is behind the record (logredo.cxx 2943-3015, 3785-3796; node.hxx 590-626). Space pages are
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
                p.Flags |= PageFlags.Empty;
                p.Dbtime = a;
                Touch(p);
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
            root.Flags = (root.Flags & ~PageFlags.ParentOfLeaf) | PageFlags.Leaf;
            root.Dbtime = a;
            Touch(root);
        }

        ReplayStats.Inc(_stats.Applied, LrType.EmptyTree);
    }

    /// <summary>Common node-operation path (redo.md 5.1): dbtime rule (3.3), then the page effect.</summary>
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
            Touch(pg);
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
        Touch(pg);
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
}
