using System.Buffers.Binary;
using EseNT.Core.Diagnostics.Internal;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using EseNT.Core.Log;
using EseNT.Core.Log.Records;

namespace EseNT.Core.Redo.Internal;

internal sealed partial class RedoEngine
{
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

        EseLog.ReplayMerge2(_logger, (byte)leaf.MergeType);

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
}
