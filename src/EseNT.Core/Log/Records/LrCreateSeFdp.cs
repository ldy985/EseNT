using System.Buffers.Binary;
using EseNT.Core.Enums;
using EseNT.Core.Pages;

namespace EseNT.Core.Log.Records;

/// <summary>
/// CreateSingleExtentFDP (lrtyp 25), LRCREATESEFDP (logapi.hxx:1286): 48 bytes.
/// <code>
/// +0x00 32 LRPAGE_                  le_pgno is the root page of the new tree
/// +0x20  4 OBJID le_objidFDP
/// +0x24  4 PGNO  le_pgnoFDPParent
/// +0x28  4 CPG   le_cpgPrimary      size of the primary extent (CPG is LONG)
/// +0x2C  4 ULONG le_fPageFlags
/// </code>
/// </summary>
public readonly struct LrCreateSeFdp
{
    /// <summary>sizeof(LRCREATESEFDP).</summary>
    public const int Size = 48;

    /// <summary>Decodes the record.</summary>
    /// <param name="record">The record, starting at lrtyp.</param>
    public LrCreateSeFdp(ReadOnlySpan<byte> record)
    {
        Page = new LrPage(record);
        ObjidFdp = BinaryPrimitives.ReadUInt32LittleEndian(record[0x20..]);
        PgnoFdpParent = BinaryPrimitives.ReadUInt32LittleEndian(record[0x24..]);
        CpgPrimary = BinaryPrimitives.ReadInt32LittleEndian(record[0x28..]);
        PageFlags = (PageFlags)BinaryPrimitives.ReadUInt32LittleEndian(record[0x2C..]);
    }

    /// <summary>LRPAGE_ (0x00).</summary>
    public LrPage Page { get; }

    /// <summary>le_objidFDP (0x20).</summary>
    public uint ObjidFdp { get; }

    /// <summary>le_pgnoFDPParent (0x24).</summary>
    public uint PgnoFdpParent { get; }

    /// <summary>le_cpgPrimary (0x28).</summary>
    public int CpgPrimary { get; }

    /// <summary>le_fPageFlags (0x2C).</summary>
    public PageFlags PageFlags { get; }
}