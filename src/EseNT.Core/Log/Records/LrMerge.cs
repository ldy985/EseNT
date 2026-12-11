using System.Buffers.Binary;
using EseNT.Core.Enums;

namespace EseNT.Core.Log.Records;

/// <summary>
/// Common part of the merge records, LRMERGE_ (logapi.hxx:954): 88 bytes. Merge2 (lrtyp 63) continues with
/// <see cref="LrMergeNew"/>.
/// <code>
/// +0x00 32 LRPAGE_                        le_pgno is the page that is merged or the parent level's page
/// +0x20  4 PGNO   le_pgnoRight
/// +0x24  8 DBTIME le_dbtimeRightBefore
/// +0x2C  4 PGNO   le_pgnoLeft
/// +0x30  8 DBTIME le_dbtimeLeftBefore
/// +0x38  4 PGNO   le_pgnoParent
/// +0x3C  8 DBTIME le_dbtimeParentBefore
/// +0x44  4 PGNO   le_pgnoFDP
/// +0x48  4 OBJID  le_objidFDP
/// +0x4C  2 USHORT le_cbSizeTotal
/// +0x4E  2 USHORT le_cbSizeMaxTotal
/// +0x50  2 USHORT le_cbUncFreeDest
/// +0x52  2 USHORT mle_ilineMerge
/// +0x54  1 BYTE   m_fLRMergeFlags
/// +0x55  1 BYTE   mergetype
/// +0x56  2 USHORT le_cbKeyParentSep       length of the separator key
/// </code>
/// </summary>
public readonly struct LrMerge
{
    /// <summary>sizeof(LRMERGE_).</summary>
    public const int Size = 88;

    /// <summary>Decodes the first <see cref="Size"/> bytes of a record.</summary>
    /// <param name="record">The record, starting at lrtyp.</param>
    public LrMerge(ReadOnlySpan<byte> record)
    {
        Page = new LrPage(record);
        PgnoRight = BinaryPrimitives.ReadUInt32LittleEndian(record[0x20..]);
        DbtimeRightBefore = BinaryPrimitives.ReadInt64LittleEndian(record[0x24..]);
        PgnoLeft = BinaryPrimitives.ReadUInt32LittleEndian(record[0x2C..]);
        DbtimeLeftBefore = BinaryPrimitives.ReadInt64LittleEndian(record[0x30..]);
        PgnoParent = BinaryPrimitives.ReadUInt32LittleEndian(record[0x38..]);
        DbtimeParentBefore = BinaryPrimitives.ReadInt64LittleEndian(record[0x3C..]);
        PgnoFdp = BinaryPrimitives.ReadUInt32LittleEndian(record[0x44..]);
        ObjidFdp = BinaryPrimitives.ReadUInt32LittleEndian(record[0x48..]);
        CbSizeTotal = BinaryPrimitives.ReadUInt16LittleEndian(record[0x4C..]);
        CbSizeMaxTotal = BinaryPrimitives.ReadUInt16LittleEndian(record[0x4E..]);
        CbUncFreeDest = BinaryPrimitives.ReadUInt16LittleEndian(record[0x50..]);
        IlineMerge = BinaryPrimitives.ReadUInt16LittleEndian(record[0x52..]);
        Flags = (LrMergeFlags)record[0x54];
        MergeType = (MergeType)record[0x55];
        CbKeyParentSep = BinaryPrimitives.ReadUInt16LittleEndian(record[0x56..]);
    }

    /// <summary>LRPAGE_ (0x00).</summary>
    public LrPage Page { get; }

    /// <summary>le_pgnoRight (0x20).</summary>
    public uint PgnoRight { get; }

    /// <summary>le_dbtimeRightBefore (0x24).</summary>
    public long DbtimeRightBefore { get; }

    /// <summary>le_pgnoLeft (0x2C).</summary>
    public uint PgnoLeft { get; }

    /// <summary>le_dbtimeLeftBefore (0x30).</summary>
    public long DbtimeLeftBefore { get; }

    /// <summary>le_pgnoParent (0x38).</summary>
    public uint PgnoParent { get; }

    /// <summary>le_dbtimeParentBefore (0x3C).</summary>
    public long DbtimeParentBefore { get; }

    /// <summary>le_pgnoFDP (0x44).</summary>
    public uint PgnoFdp { get; }

    /// <summary>le_objidFDP (0x48).</summary>
    public uint ObjidFdp { get; }

    /// <summary>le_cbSizeTotal (0x4C).</summary>
    public ushort CbSizeTotal { get; }

    /// <summary>le_cbSizeMaxTotal (0x4E).</summary>
    public ushort CbSizeMaxTotal { get; }

    /// <summary>le_cbUncFreeDest (0x50).</summary>
    public ushort CbUncFreeDest { get; }

    /// <summary>mle_ilineMerge (0x52).</summary>
    public ushort IlineMerge { get; }

    /// <summary>m_fLRMergeFlags (0x54).</summary>
    public LrMergeFlags Flags { get; }

    /// <summary>mergetype (0x55).</summary>
    public MergeType MergeType { get; }

    /// <summary>le_cbKeyParentSep (0x56).</summary>
    public ushort CbKeyParentSep { get; }
}