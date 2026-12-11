using System.Buffers.Binary;

namespace EseNT.Core.Log.Records;

/// <summary>
/// FlagInsert (lrtyp 30), LRFLAGINSERT (logapi.hxx:662): 48 bytes, then the key and the data.
/// <code>
/// +0x00 44 LRNODE_
/// +0x2C  2 USHORT mle_cbKey
/// +0x2E  2 USHORT mle_cbData
/// +0x30    rgbData: key (cbKey), data (cbData)
/// </code>
/// The spans point into the record and are valid as long as it is.
/// </summary>
public readonly ref struct LrFlagInsert
{
    /// <summary>sizeof(LRFLAGINSERT).</summary>
    public const int Size = 48;

    private readonly ReadOnlySpan<byte> _record;

    /// <summary>Decodes the fixed part of the record.</summary>
    /// <param name="record">The whole record, starting at lrtyp.</param>
    public LrFlagInsert(ReadOnlySpan<byte> record)
    {
        _record = record;
        Node = new LrNode(record);
        CbKey = BinaryPrimitives.ReadUInt16LittleEndian(record[0x2C..]);
        CbData = BinaryPrimitives.ReadUInt16LittleEndian(record[0x2E..]);
    }

    /// <summary>LRNODE_ (0x00).</summary>
    public LrNode Node { get; }

    /// <summary>mle_cbKey (0x2C).</summary>
    public ushort CbKey { get; }

    /// <summary>mle_cbData (0x2E).</summary>
    public ushort CbData { get; }

    /// <summary>Length of the record: the fixed part, the key and the data.</summary>
    public int Length => Size + CbKey + CbData;

    /// <summary>Key, the first trailing part.</summary>
    public ReadOnlySpan<byte> Key => _record.Slice(Size, CbKey);

    /// <summary>Data, after the key. On a non-unique tree it tells the duplicates of a key apart.</summary>
    public ReadOnlySpan<byte> Data => _record.Slice(Size + CbKey, CbData);
}
