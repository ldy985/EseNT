using System.Buffers.Binary;
using EseNT.Core.Enums;

namespace EseNT.Core.Log.Records;

/// <summary>
/// NewPage (lrtyp 95), LRNEWPAGE (logapi.hxx:1055): 20 bytes. It has no LRPAGE_ start.
/// <code>
/// +0x00 1 LRTYP  lrtyp
/// +0x01 2 PROCID le_procid
/// +0x03 1 DBID   le_dbid
/// +0x04 4 PGNO   le_pgno
/// +0x08 4 OBJID  le_objid
/// +0x0C 8 DBTIME le_dbtimeAfter
/// </code>
/// </summary>
public readonly struct LrNewPage
{
    /// <summary>sizeof(LRNEWPAGE).</summary>
    public const int Size = 20;

    /// <summary>Decodes the record.</summary>
    /// <param name="record">The record, starting at lrtyp.</param>
    public LrNewPage(ReadOnlySpan<byte> record)
    {
        Lrtyp = (LrType)record[0];
        Procid = BinaryPrimitives.ReadUInt16LittleEndian(record[0x01..]);
        Dbid = record[0x03];
        Pgno = BinaryPrimitives.ReadUInt32LittleEndian(record[0x04..]);
        Objid = BinaryPrimitives.ReadUInt32LittleEndian(record[0x08..]);
        DbtimeAfter = BinaryPrimitives.ReadInt64LittleEndian(record[0x0C..]);
    }

    /// <summary>lrtyp (0x00).</summary>
    public LrType Lrtyp { get; }

    /// <summary>le_procid (0x01).</summary>
    public ushort Procid { get; }

    /// <summary>le_dbid (0x03).</summary>
    public byte Dbid { get; }

    /// <summary>le_pgno (0x04).</summary>
    public uint Pgno { get; }

    /// <summary>le_objid (0x08).</summary>
    public uint Objid { get; }

    /// <summary>le_dbtimeAfter (0x0C).</summary>
    public long DbtimeAfter { get; }
}