using System.Buffers.Binary;
using EseNT.Core.Enums;
using EseNT.Core.Headers;
using EseNT.Core.Storage;

namespace EseNT.Core.Log.Records;

/// <summary>
/// CreateDB (lrtyp 14), LRCREATEDB (logapi.hxx:1608): 43 bytes, then an optional VersionInfo and the path.
/// <code>
/// +0x00  1 LRTYP     lrtyp
/// +0x01  2 USHORT    le_procid
/// +0x03  1 DBID      dbid
/// +0x04  4 JET_GRBIT le_grbit
/// +0x08  4 ULONG     le_cpgDatabaseSizeMax
/// +0x0C 28 SIGNATURE signDb
/// +0x28  2 USHORT    mle_cbPath              bytes of the path, whatever its encoding
/// +0x2A  1 BYTE      m_fLRCreateDbFlags
/// +0x2B    m_rgb: VersionInfo (USHORT mle_usVersion, USHORT mle_usUpdateMajor) when fLRCreateDbVersionInfo, then the path
/// </code>
/// The span points into the record and is valid as long as it is.
/// </summary>
public readonly ref struct LrCreateDb
{
    /// <summary>sizeof(LRCREATEDB).</summary>
    public const int Size = 43;

    /// <summary>sizeof(LRCREATEDB::VersionInfo).</summary>
    private const int VersionInfoSize = 4;

    private readonly ReadOnlySpan<byte> _record;

    /// <summary>Decodes the fixed part of the record.</summary>
    /// <param name="record">The whole record, starting at lrtyp.</param>
    public LrCreateDb(ReadOnlySpan<byte> record)
    {
        _record = record;
        Lrtyp = (LrType)record[0];
        Procid = BinaryPrimitives.ReadUInt16LittleEndian(record[0x01..]);
        Dbid = record[0x03];
        Grbit = BinaryPrimitives.ReadUInt32LittleEndian(record[0x04..]);
        CpgDatabaseSizeMax = BinaryPrimitives.ReadUInt32LittleEndian(record[0x08..]);
        SignDb = new Signature(record.Slice(0x0C, Signature.Size));
        CbPath = BinaryPrimitives.ReadUInt16LittleEndian(record[0x28..]);
        Flags = (LrCreateDbFlags)record[0x2A];
    }

    /// <summary>lrtyp (0x00).</summary>
    public LrType Lrtyp { get; }

    /// <summary>le_procid (0x01).</summary>
    public ushort Procid { get; }

    /// <summary>dbid (0x03).</summary>
    public byte Dbid { get; }

    /// <summary>le_grbit (0x04).</summary>
    public uint Grbit { get; }

    /// <summary>le_cpgDatabaseSizeMax (0x08).</summary>
    public uint CpgDatabaseSizeMax { get; }

    /// <summary>signDb (0x0C).</summary>
    public Signature SignDb { get; }

    /// <summary>mle_cbPath (0x28).</summary>
    public ushort CbPath { get; }

    /// <summary>m_fLRCreateDbFlags (0x2A).</summary>
    public LrCreateDbFlags Flags { get; }

    /// <summary>Length of the record: the fixed part, the VersionInfo when present, and the path.</summary>
    public int Length => PathOffset + CbPath;

    /// <summary>mle_usVersion of the VersionInfo; 0 without one (UsVersion()).</summary>
    public ushort UsVersion => Flags.HasFlag(LrCreateDbFlags.VersionInfo) ? BinaryPrimitives.ReadUInt16LittleEndian(_record[Size..]) : (ushort)0;

    /// <summary>mle_usUpdateMajor of the VersionInfo; 0 without one (UsUpdateMajor()).</summary>
    public ushort UsUpdateMajor => Flags.HasFlag(LrCreateDbFlags.VersionInfo) ? BinaryPrimitives.ReadUInt16LittleEndian(_record[(Size + 2)..]) : (ushort)0;

    /// <summary>The path bytes: UTF-16 with <see cref="LrCreateDbFlags.UnicodeNames"/>, else ANSI.</summary>
    public ReadOnlySpan<byte> Path => _record.Slice(PathOffset, CbPath);

    private int PathOffset => Size + (Flags.HasFlag(LrCreateDbFlags.VersionInfo) ? VersionInfoSize : 0);
}