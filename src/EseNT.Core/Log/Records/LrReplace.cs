using System.Buffers.Binary;
using EseNT.Core.Enums;

namespace EseNT.Core.Log.Records;

/// <summary>
/// Replace (lrtyp 33) and ReplaceD (lrtyp 34), LRREPLACE (logapi.hxx:708): 50 bytes, then the after image (Replace) or the
/// diff stream (ReplaceD).
/// <code>
/// +0x00 44 LRNODE_
/// +0x2C  2 USHORT mle_cb          bits 0-14 (cbMask 0x7FFF): trailing length; bit 15 (fDiff2): the diff uses DIFFHDR2
/// +0x2E  2 USHORT mle_cbOldData   length of the before image, may be 0
/// +0x30  2 USHORT mle_cbNewData   length of the after image
/// +0x32    after image or diff stream (cb)
/// </code>
/// The span points into the record and is valid as long as it is.
/// </summary>
public readonly ref struct LrReplace
{
    /// <summary>sizeof(LRREPLACE).</summary>
    public const int Size = 50;

    /// <summary>cbMask (logapi.hxx:715): the length bits of mle_cb.</summary>
    private const ushort CbMask = 0x7FFF;

    private readonly ReadOnlySpan<byte> _record;

    /// <summary>Decodes the fixed part of the record.</summary>
    /// <param name="record">The whole record, starting at lrtyp.</param>
    public LrReplace(ReadOnlySpan<byte> record)
    {
        _record = record;
        Node = new LrNode(record);
        ushort cb = BinaryPrimitives.ReadUInt16LittleEndian(record[0x2C..]);
        Cb = (ushort)(cb & CbMask);
        Flags = (LrReplaceFlags)(cb & ~CbMask);
        CbOldData = BinaryPrimitives.ReadUInt16LittleEndian(record[0x2E..]);
        CbNewData = BinaryPrimitives.ReadUInt16LittleEndian(record[0x30..]);
    }

    /// <summary>LRNODE_ (0x00).</summary>
    public LrNode Node { get; }

    /// <summary>mle_cb (0x2C) without its flag bit: length of the trailing after image or diff stream.</summary>
    public ushort Cb { get; }

    /// <summary>The flag bit of mle_cb (0x2C).</summary>
    public LrReplaceFlags Flags { get; }

    /// <summary>mle_cbOldData (0x2E).</summary>
    public ushort CbOldData { get; }

    /// <summary>mle_cbNewData (0x30).</summary>
    public ushort CbNewData { get; }

    /// <summary>Length of the record: the fixed part and the trailing part.</summary>
    public int Length => Size + Cb;

    /// <summary>The after image (Replace) or the diff stream (ReplaceD).</summary>
    public ReadOnlySpan<byte> Data => _record.Slice(Size, Cb);
}