using System.Buffers.Binary;
using EseNT.Core.Enums;

namespace EseNT.Core.Log.Records;

/// <summary>
/// A further piece of a fragmented record, LRFRAGMENT (lrtyp 77, logapi.hxx:2442): 3 bytes, then the piece.
/// <code>
/// +0x00 1 LRTYP  lrtyp
/// +0x01 2 USHORT le_cbFragmentSize    length of this piece
/// </code>
/// </summary>
public readonly struct LrFragment
{
    /// <summary>sizeof(LRFRAGMENT).</summary>
    public const int Size = 3;

    /// <summary>Decodes the header of the piece.</summary>
    /// <param name="record">The bytes starting at lrtyp.</param>
    public LrFragment(ReadOnlySpan<byte> record)
    {
        Lrtyp = (LrType)record[0];
        CbFragmentSize = BinaryPrimitives.ReadUInt16LittleEndian(record[0x01..]);
    }

    /// <summary>lrtyp (0x00).</summary>
    public LrType Lrtyp { get; }

    /// <summary>le_cbFragmentSize (0x01).</summary>
    public ushort CbFragmentSize { get; }
}