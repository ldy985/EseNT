using System.Buffers.Binary;
using EseNT.Core.Enums;

namespace EseNT.Core.Log.Records;

/// <summary>
/// Common start of the transaction records, LRTRX_ (logapi.hxx:1362): 3 bytes. Refresh (lrtyp 10) is read with it.
/// <code>
/// +0x00 1 LRTYP  lrtyp
/// +0x01 2 USHORT le_procid
/// </code>
/// </summary>
public readonly struct LrTrx
{
    /// <summary>sizeof(LRTRX_).</summary>
    public const int Size = 3;

    /// <summary>Decodes the first <see cref="Size"/> bytes of a record.</summary>
    /// <param name="record">The record, starting at lrtyp.</param>
    public LrTrx(ReadOnlySpan<byte> record)
    {
        Lrtyp = (LrType)record[0];
        Procid = BinaryPrimitives.ReadUInt16LittleEndian(record[0x01..]);
    }

    /// <summary>lrtyp (0x00).</summary>
    public LrType Lrtyp { get; }

    /// <summary>le_procid (0x01).</summary>
    public ushort Procid { get; }
}