using System.Buffers.Binary;
using EseNT.Core.Enums;

namespace EseNT.Core.Log.Records;

/// <summary>
/// Undo (lrtyp 39), LRUNDO (logapi.hxx:805): 51 bytes, then the bookmark.
/// <code>
/// +0x00 44 LRNODE_
/// +0x2C  2 USHORT mle_cbBookmarkKey
/// +0x2E  2 USHORT mle_cbBookmarkData
/// +0x30  2 USHORT le_oper              version operation (ver.hxx operXxx)
/// +0x32  1 LEVEL  level                level of the version record that is undone
/// +0x33    rgbBookmark: key, data
/// </code>
/// The spans point into the record and are valid as long as it is.
/// </summary>
public readonly ref struct LrUndo
{
    /// <summary>sizeof(LRUNDO).</summary>
    public const int Size = 51;

    private readonly ReadOnlySpan<byte> _record;

    /// <summary>Decodes the fixed part of the record.</summary>
    /// <param name="record">The whole record, starting at lrtyp.</param>
    public LrUndo(ReadOnlySpan<byte> record)
    {
        _record = record;
        Node = new LrNode(record);
        CbBookmarkKey = BinaryPrimitives.ReadUInt16LittleEndian(record[0x2C..]);
        CbBookmarkData = BinaryPrimitives.ReadUInt16LittleEndian(record[0x2E..]);
        Oper = (VerOper)BinaryPrimitives.ReadUInt16LittleEndian(record[0x30..]);
        Level = record[0x32];
    }

    /// <summary>LRNODE_ (0x00).</summary>
    public LrNode Node { get; }

    /// <summary>mle_cbBookmarkKey (0x2C).</summary>
    public ushort CbBookmarkKey { get; }

    /// <summary>mle_cbBookmarkData (0x2E).</summary>
    public ushort CbBookmarkData { get; }

    /// <summary>le_oper (0x30).</summary>
    public VerOper Oper { get; }

    /// <summary>level (0x32).</summary>
    public byte Level { get; }

    /// <summary>Length of the record: the fixed part and the bookmark.</summary>
    public int Length => Size + CbBookmarkKey + CbBookmarkData;

    /// <summary>Bookmark key, the first trailing part.</summary>
    public ReadOnlySpan<byte> BookmarkKey => _record.Slice(Size, CbBookmarkKey);

    /// <summary>Bookmark data, after the key.</summary>
    public ReadOnlySpan<byte> BookmarkData => _record.Slice(Size + CbBookmarkKey, CbBookmarkData);
}