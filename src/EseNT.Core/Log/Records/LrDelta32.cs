using System.Buffers.Binary;

namespace EseNT.Core.Log.Records;

/// <summary>
/// Delta (lrtyp 37), LRDELTA32 = _LRDELTA&lt;LONG&gt; (logapi.hxx:752): 54 bytes, then the bookmark.
/// <code>
/// +0x00 44 LRNODE_
/// +0x2C  2 USHORT mle_cbBookmarkKey
/// +0x2E  2 USHORT mle_cbBookmarkData
/// +0x30  4 LONG   mle_delta            added to the value at cbOffset
/// +0x34  2 USHORT mle_cbOffset         offset of the value in the node data
/// +0x36    rgbData: bookmark key, bookmark data
/// </code>
/// The spans point into the record and are valid as long as it is.
/// </summary>
public readonly ref struct LrDelta32
{
    /// <summary>sizeof(LRDELTA32).</summary>
    public const int Size = 54;

    private readonly ReadOnlySpan<byte> _record;

    /// <summary>Decodes the fixed part of the record.</summary>
    /// <param name="record">The whole record, starting at lrtyp.</param>
    public LrDelta32(ReadOnlySpan<byte> record)
    {
        _record = record;
        Node = new LrNode(record);
        CbBookmarkKey = BinaryPrimitives.ReadUInt16LittleEndian(record[0x2C..]);
        CbBookmarkData = BinaryPrimitives.ReadUInt16LittleEndian(record[0x2E..]);
        Delta = BinaryPrimitives.ReadInt32LittleEndian(record[0x30..]);
        CbOffset = BinaryPrimitives.ReadUInt16LittleEndian(record[0x34..]);
    }

    /// <summary>LRNODE_ (0x00).</summary>
    public LrNode Node { get; }

    /// <summary>mle_cbBookmarkKey (0x2C).</summary>
    public ushort CbBookmarkKey { get; }

    /// <summary>mle_cbBookmarkData (0x2E).</summary>
    public ushort CbBookmarkData { get; }

    /// <summary>mle_delta (0x30).</summary>
    public int Delta { get; }

    /// <summary>mle_cbOffset (0x34).</summary>
    public ushort CbOffset { get; }

    /// <summary>Length of the record: the fixed part and the bookmark.</summary>
    public int Length => Size + CbBookmarkKey + CbBookmarkData;

    /// <summary>Bookmark key, the first trailing part.</summary>
    public ReadOnlySpan<byte> BookmarkKey => _record.Slice(Size, CbBookmarkKey);

    /// <summary>Bookmark data, after the key.</summary>
    public ReadOnlySpan<byte> BookmarkData => _record.Slice(Size + CbBookmarkKey, CbBookmarkData);
}
