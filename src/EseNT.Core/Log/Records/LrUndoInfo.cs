using System.Buffers.Binary;
using EseNT.Core.Enums;

namespace EseNT.Core.Log.Records;

/// <summary>
/// UndoInfo (lrtyp 36), LRUNDOINFO (logapi.hxx:829): 56 bytes, then the bookmark and the before image.
/// <code>
/// +0x00 44 LRNODE_
/// +0x2C  2 USHORT mle_cbBookmarkKey
/// +0x2E  2 USHORT mle_cbBookmarkData
/// +0x30  2 USHORT le_oper              version operation (ver.hxx operXxx)
/// +0x32  2 SHORT  le_cbMaxSize         for operReplace
/// +0x34  2 SHORT  le_cbDelta
/// +0x36  2 USHORT le_cbData
/// +0x38    rgbData: bookmark key, bookmark data, data (cbData)
/// </code>
/// The spans point into the record and are valid as long as it is.
/// </summary>
public readonly ref struct LrUndoInfo
{
    /// <summary>sizeof(LRUNDOINFO).</summary>
    public const int Size = 56;

    private readonly ReadOnlySpan<byte> _record;

    /// <summary>Decodes the fixed part of the record.</summary>
    /// <param name="record">The whole record, starting at lrtyp.</param>
    public LrUndoInfo(ReadOnlySpan<byte> record)
    {
        _record = record;
        Node = new LrNode(record);
        CbBookmarkKey = BinaryPrimitives.ReadUInt16LittleEndian(record[0x2C..]);
        CbBookmarkData = BinaryPrimitives.ReadUInt16LittleEndian(record[0x2E..]);
        Oper = (VerOper)BinaryPrimitives.ReadUInt16LittleEndian(record[0x30..]);
        CbMaxSize = BinaryPrimitives.ReadInt16LittleEndian(record[0x32..]);
        CbDelta = BinaryPrimitives.ReadInt16LittleEndian(record[0x34..]);
        CbData = BinaryPrimitives.ReadUInt16LittleEndian(record[0x36..]);
    }

    /// <summary>LRNODE_ (0x00).</summary>
    public LrNode Node { get; }

    /// <summary>mle_cbBookmarkKey (0x2C).</summary>
    public ushort CbBookmarkKey { get; }

    /// <summary>mle_cbBookmarkData (0x2E).</summary>
    public ushort CbBookmarkData { get; }

    /// <summary>le_oper (0x30).</summary>
    public VerOper Oper { get; }

    /// <summary>le_cbMaxSize (0x32).</summary>
    public short CbMaxSize { get; }

    /// <summary>le_cbDelta (0x34).</summary>
    public short CbDelta { get; }

    /// <summary>le_cbData (0x36).</summary>
    public ushort CbData { get; }

    /// <summary>Length of the record: the fixed part and the three trailing parts.</summary>
    public int Length => Size + CbBookmarkKey + CbBookmarkData + CbData;

    /// <summary>Bookmark key, the first trailing part.</summary>
    public ReadOnlySpan<byte> BookmarkKey => _record.Slice(Size, CbBookmarkKey);

    /// <summary>Bookmark data, after the key.</summary>
    public ReadOnlySpan<byte> BookmarkData => _record.Slice(Size + CbBookmarkKey, CbBookmarkData);

    /// <summary>Before image, after the bookmark.</summary>
    public ReadOnlySpan<byte> Data => _record.Slice(Size + CbBookmarkKey + CbBookmarkData, CbData);
}