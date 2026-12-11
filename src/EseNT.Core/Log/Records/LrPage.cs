using System.Buffers.Binary;
using EseNT.Core.Enums;

namespace EseNT.Core.Log.Records;

/// <summary>
/// Common start of every page-oriented log record, LRPAGE_ (logapi.hxx:376): 32 bytes.
/// <code>
/// +0x00 1 LRTYP   lrtyp
/// +0x01 2 PROCID  le_procid          session of the record
/// +0x03 1 DBID    dbid
/// +0x04 4 PGNO    le_pgno
/// +0x08 8 DBTIME  le_dbtime          dbtime of the page after the operation
/// +0x10 8 DBTIME  le_dbtimeBefore    dbtime of the page before it
/// +0x18 4 TRX     le_trxBegin0
/// +0x1C 1 LEVEL   level              transaction level
/// +0x1D 2 USHORT  mle_iline          node index on the page
/// +0x1F 1 BYTE    m_fLRPageFlags
/// </code>
/// </summary>
public readonly struct LrPage
{
    /// <summary>sizeof(LRPAGE_).</summary>
    public const int Size = 32;

    /// <summary>Decodes the first <see cref="Size"/> bytes of a record.</summary>
    /// <param name="record">The record, starting at lrtyp.</param>
    public LrPage(ReadOnlySpan<byte> record)
    {
        Lrtyp = (LrType)record[0];
        Procid = BinaryPrimitives.ReadUInt16LittleEndian(record[0x01..]);
        Dbid = record[0x03];
        Pgno = BinaryPrimitives.ReadUInt32LittleEndian(record[0x04..]);
        Dbtime = BinaryPrimitives.ReadInt64LittleEndian(record[0x08..]);
        DbtimeBefore = BinaryPrimitives.ReadInt64LittleEndian(record[0x10..]);
        TrxBegin0 = BinaryPrimitives.ReadUInt32LittleEndian(record[0x18..]);
        Level = record[0x1C];
        Iline = BinaryPrimitives.ReadUInt16LittleEndian(record[0x1D..]);
        Flags = (LrPageFlags)record[0x1F];
    }

    /// <summary>lrtyp (0x00).</summary>
    public LrType Lrtyp { get; }

    /// <summary>le_procid (0x01).</summary>
    public ushort Procid { get; }

    /// <summary>dbid (0x03).</summary>
    public byte Dbid { get; }

    /// <summary>le_pgno (0x04).</summary>
    public uint Pgno { get; }

    /// <summary>le_dbtime (0x08): DBTIME is a signed 64-bit value.</summary>
    public long Dbtime { get; }

    /// <summary>le_dbtimeBefore (0x10). -1 (dbtimeNil) on the leaf operation of a split.</summary>
    public long DbtimeBefore { get; }

    /// <summary>le_trxBegin0 (0x18).</summary>
    public uint TrxBegin0 { get; }

    /// <summary>level (0x1C).</summary>
    public byte Level { get; }

    /// <summary>mle_iline (0x1D).</summary>
    public ushort Iline { get; }

    /// <summary>m_fLRPageFlags (0x1F).</summary>
    public LrPageFlags Flags { get; }
}