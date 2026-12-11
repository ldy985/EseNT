using System.Buffers.Binary;

namespace EseNT.Core.Log.Records;

/// <summary>
/// ConvertFDP (lrtyp 26), LRCONVERTFDP_OBSOLETE (logapi.hxx:1300): 60 bytes. ConvertFDP2 (lrtyp 58) continues with
/// <see cref="LrConvertFdp"/>.
/// <code>
/// +0x00 32 LRPAGE_                       le_pgno is the root page of the tree
/// +0x20  4 OBJID le_objidFDP
/// +0x24  4 PGNO  le_pgnoOE               root page of the owned extents tree
/// +0x28  4 PGNO  le_pgnoAE               root page of the available extents tree
/// +0x2C  4 PGNO  le_pgnoFDPParent
/// +0x30  4 PGNO  le_pgnoSecondaryFirst   first page of the secondary extent
/// +0x34  4 CPG   le_cpgPrimary           size of the primary extent (CPG is LONG)
/// +0x38  4 CPG   le_cpgSecondary         size of the secondary extent
/// </code>
/// </summary>
public readonly struct LrConvertFdpObsolete
{
    /// <summary>sizeof(LRCONVERTFDP_OBSOLETE).</summary>
    public const int Size = 60;

    /// <summary>Decodes the first <see cref="Size"/> bytes of a record.</summary>
    /// <param name="record">The record, starting at lrtyp.</param>
    public LrConvertFdpObsolete(ReadOnlySpan<byte> record)
    {
        Page = new LrPage(record);
        ObjidFdp = BinaryPrimitives.ReadUInt32LittleEndian(record[0x20..]);
        PgnoOe = BinaryPrimitives.ReadUInt32LittleEndian(record[0x24..]);
        PgnoAe = BinaryPrimitives.ReadUInt32LittleEndian(record[0x28..]);
        PgnoFdpParent = BinaryPrimitives.ReadUInt32LittleEndian(record[0x2C..]);
        PgnoSecondaryFirst = BinaryPrimitives.ReadUInt32LittleEndian(record[0x30..]);
        CpgPrimary = BinaryPrimitives.ReadInt32LittleEndian(record[0x34..]);
        CpgSecondary = BinaryPrimitives.ReadInt32LittleEndian(record[0x38..]);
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

    /// <summary>le_pgnoSecondaryFirst (0x30).</summary>
    public uint PgnoSecondaryFirst { get; }

    /// <summary>le_cpgPrimary (0x34).</summary>
    public int CpgPrimary { get; }

    /// <summary>le_cpgSecondary (0x38).</summary>
    public int CpgSecondary { get; }
}
