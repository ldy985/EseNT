using System.Buffers.Binary;
using EseNT.Core.Enums;
using EseNT.Core.Headers;
using EseNT.Core.Storage;

namespace EseNT.Core.Log.Records;

/// <summary>
/// AttachDB (lrtyp 15), LRATTACHDB (logapi.hxx:1696): 75 bytes, then the path.
/// <code>
/// +0x00  1 LRTYP     lrtyp
/// +0x01  2 USHORT    le_procid
/// +0x03  1 DBID      dbid
/// +0x04  4 ULONG     le_cpgDatabaseSizeMax
/// +0x08  8 LE_LGPOS  lgposConsistent
/// +0x10 28 SIGNATURE signDb
/// +0x2C 28 SIGNATURE signLog
/// +0x48  2 USHORT    mle_cbPath              bytes of the path, whatever its encoding
/// +0x4A  1 BYTE      m_fLRAttachDbFlags
/// +0x4B    rgb: the path
/// </code>
/// The span points into the record and is valid as long as it is.
/// </summary>
public readonly ref struct LrAttachDb
{
    /// <summary>sizeof(LRATTACHDB).</summary>
    public const int Size = 75;

    private readonly ReadOnlySpan<byte> _record;

    /// <summary>Decodes the fixed part of the record.</summary>
    /// <param name="record">The whole record, starting at lrtyp.</param>
    public LrAttachDb(ReadOnlySpan<byte> record)
    {
        _record = record;
        Lrtyp = (LrType)record[0];
        Procid = BinaryPrimitives.ReadUInt16LittleEndian(record[0x01..]);
        Dbid = record[0x03];
        CpgDatabaseSizeMax = BinaryPrimitives.ReadUInt32LittleEndian(record[0x04..]);
        LgposConsistent = new LgPos(record.Slice(0x08, LgPos.Size));
        SignDb = new Signature(record.Slice(0x10, Signature.Size));
        SignLog = new Signature(record.Slice(0x2C, Signature.Size));
        CbPath = BinaryPrimitives.ReadUInt16LittleEndian(record[0x48..]);
        Flags = (LrAttachDbFlags)record[0x4A];
    }

    /// <summary>lrtyp (0x00).</summary>
    public LrType Lrtyp { get; }

    /// <summary>le_procid (0x01).</summary>
    public ushort Procid { get; }

    /// <summary>dbid (0x03).</summary>
    public byte Dbid { get; }

    /// <summary>le_cpgDatabaseSizeMax (0x04).</summary>
    public uint CpgDatabaseSizeMax { get; }

    /// <summary>lgposConsistent (0x08).</summary>
    public LgPos LgposConsistent { get; }

    /// <summary>signDb (0x10).</summary>
    public Signature SignDb { get; }

    /// <summary>signLog (0x2C).</summary>
    public Signature SignLog { get; }

    /// <summary>mle_cbPath (0x48).</summary>
    public ushort CbPath { get; }

    /// <summary>m_fLRAttachDbFlags (0x4A).</summary>
    public LrAttachDbFlags Flags { get; }

    /// <summary>Length of the record: the fixed part and the path.</summary>
    public int Length => Size + CbPath;

    /// <summary>The path bytes: UTF-16 with <see cref="LrAttachDbFlags.UnicodeNames"/>, else ANSI.</summary>
    public ReadOnlySpan<byte> Path => _record.Slice(Size, CbPath);
}