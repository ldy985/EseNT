using System.Buffers.Binary;
using EseNT.Core.Enums;
using EseNT.Core.Pages;

namespace EseNT.Core.Log.Records;

/// <summary>
/// Common part of the split records, LRSPLIT_ (logapi.hxx:873): 102 bytes. Split2 (lrtyp 62) continues with
/// <see cref="LrSplitNew"/>.
/// <code>
/// +0x00 32 LRPAGE_                       le_pgno is the page that is split
/// +0x20  4 PGNO   le_pgnoNew             0: this level does not split
/// +0x24  4 PGNO   le_pgnoRight           leaf only
/// +0x28  8 DBTIME le_dbtimeRightBefore
/// +0x30  4 PGNO   le_pgnoParent
/// +0x34  8 DBTIME le_dbtimeParentBefore
/// +0x3C  4 PGNO   le_pgnoFDP
/// +0x40  4 OBJID  le_objidFDP
/// +0x44  1 BYTE   splittype
/// +0x45  1 BYTE   splitoper
/// +0x46  2 USHORT le_ilineOper
/// +0x48  2 USHORT le_ilineSplit
/// +0x4A  2 USHORT le_clines
/// +0x4C  4 ULONG  le_fNewPageFlags
/// +0x50  4 ULONG  le_fSplitPageFlags
/// +0x54  2 SHORT  le_cbUncFreeSrc
/// +0x56  2 SHORT  le_cbUncFreeDest
/// +0x58  4 LONG   le_ilinePrefixSplit
/// +0x5C  4 LONG   le_ilinePrefixNew
/// +0x60  2 USHORT le_cbPrefixSplitOld
/// +0x62  2 USHORT le_cbPrefixSplitNew
/// +0x64  2 USHORT le_cbKeyParent         length of the key to insert in the parent
/// </code>
/// </summary>
public readonly struct LrSplit
{
    /// <summary>sizeof(LRSPLIT_).</summary>
    public const int Size = 102;

    /// <summary>Decodes the first <see cref="Size"/> bytes of a record.</summary>
    /// <param name="record">The record, starting at lrtyp.</param>
    public LrSplit(ReadOnlySpan<byte> record)
    {
        Page = new LrPage(record);
        PgnoNew = BinaryPrimitives.ReadUInt32LittleEndian(record[0x20..]);
        PgnoRight = BinaryPrimitives.ReadUInt32LittleEndian(record[0x24..]);
        DbtimeRightBefore = BinaryPrimitives.ReadInt64LittleEndian(record[0x28..]);
        PgnoParent = BinaryPrimitives.ReadUInt32LittleEndian(record[0x30..]);
        DbtimeParentBefore = BinaryPrimitives.ReadInt64LittleEndian(record[0x34..]);
        PgnoFdp = BinaryPrimitives.ReadUInt32LittleEndian(record[0x3C..]);
        ObjidFdp = BinaryPrimitives.ReadUInt32LittleEndian(record[0x40..]);
        SplitType = (SplitType)record[0x44];
        SplitOper = (SplitOper)record[0x45];
        IlineOper = BinaryPrimitives.ReadUInt16LittleEndian(record[0x46..]);
        IlineSplit = BinaryPrimitives.ReadUInt16LittleEndian(record[0x48..]);
        Clines = BinaryPrimitives.ReadUInt16LittleEndian(record[0x4A..]);
        NewPageFlags = (PageFlags)BinaryPrimitives.ReadUInt32LittleEndian(record[0x4C..]);
        SplitPageFlags = (PageFlags)BinaryPrimitives.ReadUInt32LittleEndian(record[0x50..]);
        CbUncFreeSrc = BinaryPrimitives.ReadInt16LittleEndian(record[0x54..]);
        CbUncFreeDest = BinaryPrimitives.ReadInt16LittleEndian(record[0x56..]);
        IlinePrefixSplit = BinaryPrimitives.ReadInt32LittleEndian(record[0x58..]);
        IlinePrefixNew = BinaryPrimitives.ReadInt32LittleEndian(record[0x5C..]);
        CbPrefixSplitOld = BinaryPrimitives.ReadUInt16LittleEndian(record[0x60..]);
        CbPrefixSplitNew = BinaryPrimitives.ReadUInt16LittleEndian(record[0x62..]);
        CbKeyParent = BinaryPrimitives.ReadUInt16LittleEndian(record[0x64..]);
    }

    /// <summary>LRPAGE_ (0x00).</summary>
    public LrPage Page { get; }

    /// <summary>le_pgnoNew (0x20).</summary>
    public uint PgnoNew { get; }

    /// <summary>le_pgnoRight (0x24).</summary>
    public uint PgnoRight { get; }

    /// <summary>le_dbtimeRightBefore (0x28).</summary>
    public long DbtimeRightBefore { get; }

    /// <summary>le_pgnoParent (0x30).</summary>
    public uint PgnoParent { get; }

    /// <summary>le_dbtimeParentBefore (0x34).</summary>
    public long DbtimeParentBefore { get; }

    /// <summary>le_pgnoFDP (0x3C).</summary>
    public uint PgnoFdp { get; }

    /// <summary>le_objidFDP (0x40).</summary>
    public uint ObjidFdp { get; }

    /// <summary>splittype (0x44).</summary>
    public SplitType SplitType { get; }

    /// <summary>splitoper (0x45).</summary>
    public SplitOper SplitOper { get; }

    /// <summary>le_ilineOper (0x46).</summary>
    public ushort IlineOper { get; }

    /// <summary>le_ilineSplit (0x48).</summary>
    public ushort IlineSplit { get; }

    /// <summary>le_clines (0x4A): node count of the split page with the operation applied.</summary>
    public ushort Clines { get; }

    /// <summary>le_fNewPageFlags (0x4C).</summary>
    public PageFlags NewPageFlags { get; }

    /// <summary>le_fSplitPageFlags (0x50).</summary>
    public PageFlags SplitPageFlags { get; }

    /// <summary>le_cbUncFreeSrc (0x54).</summary>
    public short CbUncFreeSrc { get; }

    /// <summary>le_cbUncFreeDest (0x56).</summary>
    public short CbUncFreeDest { get; }

    /// <summary>le_ilinePrefixSplit (0x58).</summary>
    public int IlinePrefixSplit { get; }

    /// <summary>le_ilinePrefixNew (0x5C).</summary>
    public int IlinePrefixNew { get; }

    /// <summary>le_cbPrefixSplitOld (0x60).</summary>
    public ushort CbPrefixSplitOld { get; }

    /// <summary>le_cbPrefixSplitNew (0x62).</summary>
    public ushort CbPrefixSplitNew { get; }

    /// <summary>le_cbKeyParent (0x64).</summary>
    public ushort CbKeyParent { get; }
}