using System.Buffers.Binary;
using EseNT.Core.Enums;

namespace EseNT.Core.Log.Records;

/// <summary>
/// DetachDB (lrtyp 16), LRDETACHDB on LRDETACHCOMMON (logapi.hxx:1739, 1767): 7 bytes, then the path.
/// <code>
/// +0x00 1 LRTYP  lrtyp
/// +0x01 2 USHORT le_procid
/// +0x03 1 DBID   dbid
/// +0x04 2 USHORT mle_cbPath
/// +0x06 1 BYTE   m_fLRDetachDbFlags
/// +0x07   rgb: the path
/// </code>
/// The span points into the record and is valid as long as it is.
/// </summary>
public readonly ref struct LrDetachDb
{
    /// <summary>sizeof(LRDETACHDB).</summary>
    public const int Size = 7;

    private readonly ReadOnlySpan<byte> _record;

    /// <summary>Decodes the fixed part of the record.</summary>
    /// <param name="record">The whole record, starting at lrtyp.</param>
    public LrDetachDb(ReadOnlySpan<byte> record)
    {
        _record = record;
        Lrtyp = (LrType)record[0];
        Procid = BinaryPrimitives.ReadUInt16LittleEndian(record[0x01..]);
        Dbid = record[0x03];
        CbPath = BinaryPrimitives.ReadUInt16LittleEndian(record[0x04..]);
        Flags = (LrDetachDbFlags)record[0x06];
    }

    /// <summary>lrtyp (0x00).</summary>
    public LrType Lrtyp { get; }

    /// <summary>le_procid (0x01).</summary>
    public ushort Procid { get; }

    /// <summary>dbid (0x03).</summary>
    public byte Dbid { get; }

    /// <summary>mle_cbPath (0x04).</summary>
    public ushort CbPath { get; }

    /// <summary>m_fLRDetachDbFlags (0x06).</summary>
    public LrDetachDbFlags Flags { get; }

    /// <summary>Length of the record: the fixed part and the path.</summary>
    public int Length => Size + CbPath;

    /// <summary>The path bytes: UTF-16 with <see cref="LrDetachDbFlags.UnicodeNames"/>, else ANSI.</summary>
    public ReadOnlySpan<byte> Path => _record.Slice(Size, CbPath);
}