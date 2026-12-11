using System.Buffers.Binary;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;

namespace EseNT.Core.Pages;

/// <summary>
/// Page header of a small page (2K to 8K), PGHDR (cpage.hxx; page.md 2.1): 40 bytes, packed, little-endian. It is also the first
/// 40 bytes of the large-page header, <see cref="PageHeader2"/>.
/// <code>
/// 0x00 8 XECHECKSUM checksum
/// 0x08 8 DBTIME     dbtimeDirtied
/// 0x10 4 PGNO       pgnoPrev
/// 0x14 4 PGNO       pgnoNext
/// 0x18 4 OBJID      objidFDP
/// 0x1C 2 USHORT     cbFree
/// 0x1E 2 USHORT     cbUncommittedFree
/// 0x20 2 USHORT     ibMicFree
/// 0x22 2 USHORT     itagState          itagMicFree (bits 0-11), ctagReserved (bits 12-15)
/// 0x24 4 ULONG      fFlags
/// </code>
/// </summary>
public class PageHeader
{
    /// <summary>sizeof(PGHDR).</summary>
    public const int Size = 40;

    /// <summary>Decodes a PGHDR from the start of a page.</summary>
    /// <param name="page">The page bytes; at least <see cref="Size"/>.</param>
    public PageHeader(ReadOnlySpan<byte> page)
    {
        if (page.Length < Size)
        {
            throw new EseCorruptException($"page of {page.Length} bytes is shorter than its header");
        }

        Checksum = BinaryPrimitives.ReadUInt64LittleEndian(page);
        DbtimeDirtied = BinaryPrimitives.ReadInt64LittleEndian(page[0x08..]);
        PgnoPrev = BinaryPrimitives.ReadUInt32LittleEndian(page[0x10..]);
        PgnoNext = BinaryPrimitives.ReadUInt32LittleEndian(page[0x14..]);
        ObjidFdp = BinaryPrimitives.ReadUInt32LittleEndian(page[0x18..]);
        CbFree = BinaryPrimitives.ReadUInt16LittleEndian(page[0x1C..]);
        CbUncommittedFree = BinaryPrimitives.ReadUInt16LittleEndian(page[0x1E..]);
        IbMicFree = BinaryPrimitives.ReadUInt16LittleEndian(page[0x20..]);
        ItagState = BinaryPrimitives.ReadUInt16LittleEndian(page[0x22..]);
        Flags = (PageFlags)BinaryPrimitives.ReadUInt32LittleEndian(page[0x24..]);
    }

    /// <summary>checksum (0x00): low dword XOR32, high dword pgno (old format) or ECC (new format); page.md 4.</summary>
    public ulong Checksum { get; }

    /// <summary>dbtimeDirtied (0x08): database time when the page was last changed (redo.md 3.3).</summary>
    public long DbtimeDirtied { get; }

    /// <summary>pgnoPrev (0x10): previous sibling, 0 for none.</summary>
    public uint PgnoPrev { get; }

    /// <summary>pgnoNext (0x14): next sibling; 0 ends the chain.</summary>
    public uint PgnoNext { get; }

    /// <summary>objidFDP (0x18): object id of the tree that owns the page.</summary>
    public uint ObjidFdp { get; }

    /// <summary>cbFree (0x1C): free bytes.</summary>
    public ushort CbFree { get; }

    /// <summary>cbUncommittedFree (0x1E): free bytes a rollback may reclaim.</summary>
    public ushort CbUncommittedFree { get; }

    /// <summary>ibMicFree (0x20): start of the free gap, as an offset into the data area.</summary>
    public ushort IbMicFree { get; }

    /// <summary>itagState (0x22) as stored. See <see cref="ItagMicFree"/> and <see cref="CtagReserved"/>.</summary>
    public ushort ItagState { get; }

    /// <summary>fFlags (0x24), page.md 3.1.</summary>
    public PageFlags Flags { get; }

    /// <summary>itagMicFree = itagState &amp; 0x0FFF: the number of tags in use (page.md 2.1, 4.2).</summary>
    public ushort ItagMicFree => (ushort)(ItagState & 0x0FFF);

    /// <summary>ctagReserved = max(1, itagState &gt;&gt; 12) (page.md 2.1; the binary applies no 0x7000 mask, delta9620.md 5).</summary>
    public ushort CtagReserved => (ushort)Math.Max(1, ItagState >> 12);
}