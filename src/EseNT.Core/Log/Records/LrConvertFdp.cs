using System.Buffers.Binary;
using EseNT.Core.Enums;
using EseNT.Core.Pages;

namespace EseNT.Core.Log.Records;

/// <summary>
/// ConvertFDP2 (lrtyp 58), LRCONVERTFDP (logapi.hxx:1320): 68 bytes.
/// <code>
/// +0x00 60 LRCONVERTFDP_OBSOLETE
/// +0x3C  4 UINT  le_rgbitAvail      the single-extent availability map
/// +0x40  4 ULONG le_fCpageFlags     page flags
/// </code>
/// </summary>
public readonly struct LrConvertFdp
{
    /// <summary>sizeof(LRCONVERTFDP).</summary>
    public const int Size = 68;

    /// <summary>Decodes the record.</summary>
    /// <param name="record">The record, starting at lrtyp.</param>
    public LrConvertFdp(ReadOnlySpan<byte> record)
    {
        Convert = new LrConvertFdpObsolete(record);
        RgbitAvail = BinaryPrimitives.ReadUInt32LittleEndian(record[0x3C..]);
        CpageFlags = (PageFlags)BinaryPrimitives.ReadUInt32LittleEndian(record[0x40..]);
    }

    /// <summary>LRCONVERTFDP_OBSOLETE (0x00).</summary>
    public LrConvertFdpObsolete Convert { get; }

    /// <summary>le_rgbitAvail (0x3C).</summary>
    public uint RgbitAvail { get; }

    /// <summary>le_fCpageFlags (0x40).</summary>
    public PageFlags CpageFlags { get; }
}