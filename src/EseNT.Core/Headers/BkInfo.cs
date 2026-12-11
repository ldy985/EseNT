using System.Buffers.Binary;
using EseNT.Core.Log;

namespace EseNT.Core.Headers;

/// <summary>
/// BKINFO (daedef.hxx:2306-2312), 24 bytes, packed:
/// <code>
/// +0   8 LE_LGPOS le_lgposMark
/// +8   8 LOGTIME  logtimeMark
/// +16  4 ULONG    le_genLow
/// +20  4 ULONG    le_genHigh
/// </code>
/// </summary>
public readonly record struct BkInfo
{
    /// <summary>Size of a BKINFO in bytes.</summary>
    public const int Size = 24;

    /// <summary>Reads a BKINFO from its 24 bytes.</summary>
    public BkInfo(ReadOnlySpan<byte> bkinfo)
    {
        LgposMark = new LgPos(bkinfo);
        LogtimeMark = new LogTime(bkinfo.Slice(8, LogTime.Size));
        GenLow = BinaryPrimitives.ReadUInt32LittleEndian(bkinfo[16..]);
        GenHigh = BinaryPrimitives.ReadUInt32LittleEndian(bkinfo[20..]);
    }

    /// <summary>le_lgposMark (+0): log position of the backup mark.</summary>
    public LgPos LgposMark { get; }

    /// <summary>logtimeMark (+8).</summary>
    public LogTime LogtimeMark { get; }

    /// <summary>le_genLow (+16): first generation of the backup set.</summary>
    public uint GenLow { get; }

    /// <summary>le_genHigh (+20): last generation of the backup set.</summary>
    public uint GenHigh { get; }
}