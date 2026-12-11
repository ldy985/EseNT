using System.Buffers.Binary;
using System.Text;
using EseNT.Core.Enums;

namespace EseNT.Core.Log;

/// <summary>
/// DBMS_PARAM (daedef.hxx:3835-3850), 567 bytes, packed: the engine parameters copied into a log file header and a checkpoint.
/// <code>
/// +0   261 CHAR  szSystemPathDebugOnly[261]
/// +261 261 CHAR  szLogFilePathDebugOnly[261]
/// +522   1 BYTE  fDBMSPARAMFlags
/// +523   4 ULONG le_lSessionsMax
/// +527   4 ULONG le_lOpenTablesMax
/// +531   4 ULONG le_lVerPagesMax
/// +535   4 ULONG le_lCursorsMax
/// +539   4 ULONG le_lLogBuffers
/// +543   4 ULONG le_lcsecLGFile
/// +547   4 ULONG le_ulCacheSizeMax
/// +551  16 BYTE  rgbReserved[16]
/// </code>
/// The two paths are informational (the source names them DebugOnly).
/// </summary>
public sealed class DbmsParam
{
    /// <summary>sizeof(DBMS_PARAM).</summary>
    public const int Size = 567;

    private const int CchPath = 261;

    /// <summary>Decodes a DBMS_PARAM from its 567 bytes.</summary>
    public DbmsParam(ReadOnlySpan<byte> dbmsParam)
    {
        SystemPath = Path(dbmsParam[..CchPath]);
        LogFilePath = Path(dbmsParam.Slice(CchPath, CchPath));
        Flags = (DbmsParamFlags)dbmsParam[522];
        SessionsMax = BinaryPrimitives.ReadUInt32LittleEndian(dbmsParam[523..]);
        OpenTablesMax = BinaryPrimitives.ReadUInt32LittleEndian(dbmsParam[527..]);
        VerPagesMax = BinaryPrimitives.ReadUInt32LittleEndian(dbmsParam[531..]);
        CursorsMax = BinaryPrimitives.ReadUInt32LittleEndian(dbmsParam[535..]);
        LogBuffers = BinaryPrimitives.ReadUInt32LittleEndian(dbmsParam[539..]);
        CsecLGFile = BinaryPrimitives.ReadUInt32LittleEndian(dbmsParam[543..]);
        CacheSizeMax = BinaryPrimitives.ReadUInt32LittleEndian(dbmsParam[547..]);
        Reserved = BinaryPrimitives.ReadUInt128LittleEndian(dbmsParam[551..]);
    }

    /// <summary>szSystemPathDebugOnly (+0), up to its NUL terminator.</summary>
    public string SystemPath { get; }

    /// <summary>szLogFilePathDebugOnly (+261), up to its NUL terminator.</summary>
    public string LogFilePath { get; }

    /// <summary>fDBMSPARAMFlags (+522).</summary>
    public DbmsParamFlags Flags { get; }

    /// <summary>le_lSessionsMax (+523).</summary>
    public uint SessionsMax { get; }

    /// <summary>le_lOpenTablesMax (+527).</summary>
    public uint OpenTablesMax { get; }

    /// <summary>le_lVerPagesMax (+531).</summary>
    public uint VerPagesMax { get; }

    /// <summary>le_lCursorsMax (+535).</summary>
    public uint CursorsMax { get; }

    /// <summary>le_lLogBuffers (+539).</summary>
    public uint LogBuffers { get; }

    /// <summary>le_lcsecLGFile (+543).</summary>
    public uint CsecLGFile { get; }

    /// <summary>le_ulCacheSizeMax (+547).</summary>
    public uint CacheSizeMax { get; }

    /// <summary>rgbReserved (+551, 16 bytes), as a little-endian number.</summary>
    public UInt128 Reserved { get; }

    private static string Path(ReadOnlySpan<byte> sz)
    {
        int end = sz.IndexOf((byte)0);
        return Encoding.Latin1.GetString(end < 0 ? sz : sz[..end]);
    }
}