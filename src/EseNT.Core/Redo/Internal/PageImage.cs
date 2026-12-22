using System.Buffers.Binary;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using EseNT.Core.Log;
using EseNT.Core.Pages;

namespace EseNT.Core.Redo.Internal;

/// <summary>
/// Mutable logical image of one page used by the replay overlay (redo.md 8; logical equivalence, not byte identity).
/// Serialized on demand to the on-disk layout (page.md 2, 4) so the existing cursor and Page class read it unchanged.
/// </summary>
internal sealed class PageImage
{
    private byte[]? _bytes;

    public required uint Pgno { get; init; }
    public required int PageSize { get; init; }

    /// <summary>dbtimeDirtied (redo.md 3.3, "P").</summary>
    public long Dbtime { get; set; }

    /// <summary>fFlags (page.md 3.1).</summary>
    public PageFlags Flags { get; set; }

    /// <summary>objidFDP (page.md 2.1).</summary>
    public uint ObjidFdp { get; set; }

    public uint PgnoPrev { get; set; }
    public uint PgnoNext { get; set; }

    /// <summary>ctagReserved; tag 0 is the external header (redo.md 8, btree.md 2.3).</summary>
    public int CtagReserved { get; set; } = 1;

    /// <summary>Space-tree page whose node content is not reproduced (created by ConvertFDP2 or CreateMultipleExtentFDP,
    /// see SPEC_GAPS.md Phase 2). Node operations on it advance the dbtime only.</summary>
    public bool Opaque { get; set; }

    /// <summary>Tag 0 bytes: external header / common prefix (SetExternalHeader, redo.md 5.2).</summary>
    public byte[] ExternalHeader { get; set; } = Array.Empty<byte>();

    /// <summary>Nodes in line order; index i is iline i (redo.md 5.1: itag = iline + ctagReserved).</summary>
    public List<PageNode> Nodes { get; } = new();

    public bool Small => PageSize <= 0x2000;

    private int HeaderSize => Small ? 40 : 80;

    private (LgPos Pos, LrType Type)? _lastTouch;

    /// <summary>The last record that changed this page image, for the tool's page listings; empty when none did.</summary>
    public string LastTouch => _lastTouch is { } last ? $"{last.Pos} lrtyp {(byte)last.Type}" : "";

    /// <summary>Notes that the record at <paramref name="pos"/> changed the image; the cached bytes are dropped.</summary>
    public void Touch(LgPos pos, LrType type)
    {
        _bytes = null;
        _lastTouch = (pos, type);
    }

    /// <summary>Empty page (all zero, dbtime 0), as for pages beyond EOF or uninitialized (redo.md 3.4).</summary>
    public static PageImage Empty(uint pgno, int pageSize) => new() { Pgno = pgno, PageSize = pageSize };

    /// <summary>Loads a page from its on-disk bytes (already checksum-verified or all zero).</summary>
    public static PageImage FromBytes(uint pgno, int pageSize, byte[] bytes)
    {
        if (bytes.AsSpan().IndexOfAnyExcept((byte)0) < 0)
        {
            return Empty(pgno, pageSize);
        }

        var p = new Page(pgno, pageSize, bytes);
        var img = new PageImage
        {
            Pgno = pgno,
            PageSize = pageSize,
            Dbtime = p.Header.DbtimeDirtied,
            Flags = p.Header.Flags,
            ObjidFdp = p.Header.ObjidFdp,
            PgnoPrev = p.Header.PgnoPrev,
            PgnoNext = p.Header.PgnoNext,
            CtagReserved = p.Header.CtagReserved,
        };
        if (p.Header.ItagMicFree > 0)
        {
            Tag tag0 = p.GetTag(0);
            if (tag0.Cb > 0)
            {
                img.ExternalHeader = bytes.AsSpan(p.HeaderSize + tag0.Ib, tag0.Cb).ToArray();
            }

            // The image owns its nodes (replay changes them), so key and data are copied out of the page here.
            var prefix = p.CommonPrefix();
            for (int itag = p.Header.CtagReserved; itag < p.Header.ItagMicFree; itag++)
            {
                Node n = p.ReadNode(itag, prefix);
                img.Nodes.Add(new PageNode { Key = n.KeyToArray(), Data = n.Data.ToArray(), Flags = n.Flags });
            }
        }

        return img;
    }

    /// <summary>
    /// Tag 0 prefix for a non-root page without a stored external header: the prefix of the first key (any length up to the longest match with another key)
    /// that gives the smallest serialized size. Each node is then compressed against it (common prefix, up to its length),
    /// as the engine does; a single shared prefix of all keys is often shorter than the best one.
    /// </summary>
    private byte[] ChooseTag0()
    {
        if (Nodes.Count < 2 || Nodes[0].Key.Length == 0)
        {
            return Array.Empty<byte>();
        }

        byte[] best = Array.Empty<byte>();
        long bestSize = SerializedNodeBytes(best);
        // No fixed cap: a longer prefix can only help up to the longest match any other key has with the first key.
        int maxLen = 0;
        for (int i = 1; i < Nodes.Count; i++)
        {
            int m = 0;
            int lim = Math.Min(Nodes[0].Key.Length, Nodes[i].Key.Length);
            while (m < lim && Nodes[0].Key[m] == Nodes[i].Key[m])
            {
                m++;
            }

            maxLen = Math.Max(maxLen, m);
        }

        for (int len = 1; len <= maxLen; len++)
        {
            var cand = Nodes[0].Key.AsSpan(0, len).ToArray();
            long size = SerializedNodeBytes(cand);
            if (size < bestSize)
            {
                bestSize = size;
                best = cand;
            }
        }

        return best;
    }

    /// <summary>
    /// Exhaustive tag 0 choice for a page that does not fit with the cheap choice: the engine's prefix is a prefix of any key on
    /// the page (not necessarily the first), so every shared prefix of two keys is tried and the smallest serialization wins.
    /// </summary>
    private byte[] ChooseTag0Thorough()
    {
        byte[] best = Array.Empty<byte>();
        long bestSize = SerializedNodeBytes(best);
        var seen = new HashSet<string>();
        for (int j = 0; j < Nodes.Count; j++)
        {
            var kj = Nodes[j].Key;
            for (int k = j + 1; k < Nodes.Count; k++)
            {
                var kk = Nodes[k].Key;
                int lim = Math.Min(kj.Length, kk.Length);
                int m = 0;
                while (m < lim && kj[m] == kk[m])
                {
                    m++;
                }

                if (m <= 2 || !seen.Add(j + ":" + m))
                {
                    continue;
                }

                var cand = kj.AsSpan(0, m).ToArray();
                long size = SerializedNodeBytes(cand) + cand.Length;
                if (size < bestSize)
                {
                    bestSize = size;
                    best = cand;
                }
            }
        }

        return best;
    }

    /// <summary>Bytes of all node entries (2 or 4 header bytes, suffix, data, 4-byte tag) when compressed against prefix.</summary>
    private long SerializedNodeBytes(byte[] prefix)
    {
        long total = 0;
        foreach (var n in Nodes)
        {
            int e = 0;
            int lim = Math.Min(prefix.Length, n.Key.Length);
            while (e < lim && n.Key[e] == prefix[e])
            {
                e++;
            }

            if (e <= 2)
            {
                e = 0; // the engine compresses a node only when its shared prefix is longer than cbPrefixOverhead (2): node.cxx 254, 335
            }

            total += (e > 0 ? 4 : 2) + (n.Key.Length - e) + n.Data.Length + 4;
        }

        return total;
    }

    /// <summary>Serializes the image to one page (page.md 2.1-2.2 header, 2.3 tags, 4.2 offsets).</summary>
    public byte[] ToBytes()
    {
        if (_bytes is not null)
        {
            return _bytes;
        }

        var b = new byte[PageSize];
        int hdr = HeaderSize;
        int tagCount = CtagReserved + Nodes.Count;
        int pos = hdr;

        void Tag(int itag, int cb, int ib)
        {
            int t = PageSize - 4 * (itag + 1);
            ushort w0 = (ushort)(cb & (Small ? 0x1FFF : 0x7FFF));
            ushort w1 = (ushort)ib;
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(t), w0);
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(t + 2), w1);
        }

        // Tag 0 for serialization: the stored external header, or for a non-root page with none stored the prefix that
        // makes the page smallest (ChooseTag0). Logical content is unchanged; the reader returns the full keys.
        // The stored tag 0 of a non-root page is only the key prefix someone chose; any prefix gives the same logical page.
        // Keep the stored one unless the best computed prefix makes the page smaller (it may not fit otherwise).
        byte[] tag0 = ExternalHeader;
        if (!Flags.HasFlag(PageFlags.Root))
        {
            byte[] best = ChooseTag0();
            if (tag0.Length == 0 || SerializedNodeBytes(best) + best.Length < SerializedNodeBytes(tag0) + tag0.Length)
            {
                tag0 = best;
            }

            if (SerializedNodeBytes(tag0) + tag0.Length + 4L * (CtagReserved + Nodes.Count) + hdr > PageSize)
            {
                var thorough = ChooseTag0Thorough();
                if (SerializedNodeBytes(thorough) + thorough.Length < SerializedNodeBytes(tag0) + tag0.Length)
                {
                    tag0 = thorough;
                }
            }
        }

        if (pos + tag0.Length + 4 * tagCount > PageSize)
        {
            throw new EseCorruptException($"page {Pgno}: external header does not fit");
        }

        // Tag ib values are relative to the end of the page header (page.md 2.3; Page.Tag adds HeaderSize).
        tag0.CopyTo(b.AsSpan(pos));
        Tag(0, tag0.Length, pos - hdr);
        pos += tag0.Length;
        for (int itag = 1; itag < CtagReserved; itag++)
        {
            Tag(itag, 0, pos - hdr);
        }

        for (int i = 0; i < Nodes.Count; i++)
        {
            var n = Nodes[i];
            // Non-root pages: tag 0 is the common prefix (Page.CommonPrefix). A key that starts with it is written
            // prefix-compressed (flag 0x4: prefixLen word, suffixLen word, suffix), as the original page did.
            // prefixLen = longest common prefix of the key and the common prefix (at most its length).
            int e = 0;
            if (!Flags.HasFlag(PageFlags.Root))
            {
                int lim = Math.Min(tag0.Length, n.Key.Length);
                while (e < lim && n.Key[e] == tag0[e])
                {
                    e++;
                }
            }

            if (e <= 2)
            {
                e = 0; // node.cxx 254, 335: a prefix of 2 bytes or less is not worth its 2-byte overhead
            }

            bool comp = e > 0;
            int suffixLen = n.Key.Length - e;
            int size = (comp ? 4 : 2) + suffixLen + n.Data.Length;
            if (pos + size + 4 * tagCount > PageSize)
            {
                throw new EseCorruptException($"page {Pgno}: page overflow when serializing {Nodes.Count} nodes (cbPage {PageSize})");
            }

            // Node flags 0x1 (versioned), 0x2 (deleted), 0x4 (compressed). Small pages keep them in the tag ib word,
            // large pages in the top bits of the node's first word (Page.Tag, Page.ReadNode).
            int flagsOut = (int)(n.Flags & (NodeFlags.Version | NodeFlags.Deleted)) | (comp ? (int)NodeFlags.Compressed : 0);
            int firstLen = comp ? e : suffixLen;
            int p = pos;
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(p), (ushort)(firstLen | (Small ? 0 : flagsOut << 13)));
            p += 2;
            if (comp)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(p), (ushort)suffixLen);
                p += 2;
            }

            n.Key.AsSpan(comp ? e : 0, suffixLen).CopyTo(b.AsSpan(p));
            p += suffixLen;
            n.Data.CopyTo(b.AsSpan(p));
            int ibWord = Small ? (pos - hdr) | (flagsOut << 13) : pos - hdr;
            Tag(CtagReserved + i, size, ibWord);
            pos += size;
        }

        BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(0x08), Dbtime);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0x10), PgnoPrev);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0x14), PgnoNext);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0x18), ObjidFdp);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(0x20), (ushort)pos);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(0x22), (ushort)((tagCount & 0xFFF) | (CtagReserved << 12)));
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0x24), (uint)Flags);
        if (!Small)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0x40), Pgno);
        }

        _bytes = b;
        return b;
    }
}