using System.Buffers.Binary;
using EseNT.Core.Enums;
using EseNT.Core.Pages;

namespace EseNT.Core.Log.Records;

/// <summary>
/// CreateMultipleExtentFDP (lrtyp 24), LRCREATEMEFDP (logapi.hxx:1270): 56 bytes.
/// <code>
/// +0x00 32 LRPAGE_                  le_pgno is the root page of the new tree
/// +0x20  4 OBJID le_objidFDP
/// +0x24  4 PGNO  le_pgnoOE          root page of the owned extents tree
/// +0x28  4 PGNO  le_pgnoAE          root page of the available extents tree
/// +0x2C  4 PGNO  le_pgnoFDPParent
/// +0x30  4 CPG   le_cpgPrimary      size of the primary extent (CPG is LONG)
/// +0x34  4 ULONG le_fPageFlags
/// </code>
/// </summary>
public readonly struct LrCreateMeFdp
{
    /// <summary>sizeof(LRCREATEMEFDP).</summary>
    public const int Size = 56;

    /// <summary>Decodes the record.</summary>
    /// <param name="record">The record, starting at lrtyp.</param>
    public LrCreateMeFdp(ReadOnlySpan<byte> record)
    {
        Page = new LrPage(record);
        ObjidFdp = BinaryPrimitives.ReadUInt32LittleEndian(record[0x20..]);
        PgnoOe = BinaryPrimitives.ReadUInt32LittleEndian(record[0x24..]);
        PgnoAe = BinaryPrimitives.ReadUInt32LittleEndian(record[0x28..]);
        PgnoFdpParent = BinaryPrimitives.ReadUInt32LittleEndian(record[0x2C..]);
        CpgPrimary = BinaryPrimitives.ReadInt32LittleEndian(record[0x30..]);
        PageFlags = (PageFlags)BinaryPrimitives.ReadUInt32LittleEndian(record[0x34..]);
    }

    /// <summary>LRPAGE_ (0x00).</summary>
    public LrPage Page { get; }

    /// <summary>le_objidFDP (0x20).</summary>
    public uint ObjidFdp { get; }

    /// <summary>le_pgnoOE (0x24).</summary>
    public uint PgnoOe { get; }

    /// <summary>le_pgnoAE (0x28).</summary>
    public uint PgnoAe { get; }

    /// <summary>le_pgnoFDPParent (0x2C).</summary>
    public uint PgnoFdpParent { get; }

    /// <summary>le_cpgPrimary (0x30).</summary>
    public int CpgPrimary { get; }

    /// <summary>le_fPageFlags (0x34).</summary>
    public PageFlags PageFlags { get; }
}