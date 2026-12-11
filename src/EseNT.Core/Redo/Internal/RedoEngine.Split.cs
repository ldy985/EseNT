using System.Buffers.Binary;
using EseNT.Core.Diagnostics.Internal;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using EseNT.Core.Log;
using EseNT.Core.Log.Records;
using EseNT.Core.Pages;
using EseNT.Core.Values;

namespace EseNT.Core.Redo.Internal;

internal sealed partial class RedoEngine
{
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
        EseLog.ReplayPreimageDecoded(_logger, (uint)preimageFlags & 0x3);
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
}
