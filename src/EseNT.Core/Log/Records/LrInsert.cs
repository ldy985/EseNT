using System.Buffers.Binary;

namespace EseNT.Core.Log.Records;

/// <summary>
/// Insert (lrtyp 29), LRINSERT (logapi.hxx:637): 50 bytes, then the key prefix, the key suffix and the data.
/// <code>
/// +0x00 44 LRNODE_
/// +0x2C  2 USHORT mle_cbSuffix
/// +0x2E  2 USHORT mle_cbPrefix
/// +0x30  2 USHORT mle_cbData
/// +0x32    prefix (cbPrefix), suffix (cbSuffix), data (cbData)
/// </code>
/// The spans point into the record and are valid as long as it is.
/// </summary>
public readonly ref struct LrInsert
{
    /// <summary>sizeof(LRINSERT).</summary>
    public const int Size = 50;

    private readonly ReadOnlySpan<byte> _record;

    /// <summary>Decodes the fixed part of the record.</summary>
    /// <param name="record">The whole record, starting at lrtyp.</param>
    public LrInsert(ReadOnlySpan<byte> record)
    {
        _record = record;
        Node = new LrNode(record);
        CbSuffix = BinaryPrimitives.ReadUInt16LittleEndian(record[0x2C..]);
        CbPrefix = BinaryPrimitives.ReadUInt16LittleEndian(record[0x2E..]);
        CbData = BinaryPrimitives.ReadUInt16LittleEndian(record[0x30..]);
    }

    /// <summary>LRNODE_ (0x00).</summary>
    public LrNode Node { get; }

    /// <summary>mle_cbSuffix (0x2C).</summary>
    public ushort CbSuffix { get; }

    /// <summary>mle_cbPrefix (0x2E).</summary>
    public ushort CbPrefix { get; }

    /// <summary>mle_cbData (0x30).</summary>
    public ushort CbData { get; }

    /// <summary>Length of the record: the fixed part and the three trailing parts.</summary>
    public int Length => Size + CbPrefix + CbSuffix + CbData;

    /// <summary>Length of the key (prefix and suffix).</summary>
    public int KeyLength => CbPrefix + CbSuffix;

    /// <summary>Key prefix, the first trailing part.</summary>
    public ReadOnlySpan<byte> Prefix => _record.Slice(Size, CbPrefix);

    /// <summary>Key suffix, after the prefix.</summary>
    public ReadOnlySpan<byte> Suffix => _record.Slice(Size + CbPrefix, CbSuffix);

    /// <summary>Node data, after the key.</summary>
    public ReadOnlySpan<byte> Data => _record.Slice(Size + CbPrefix + CbSuffix, CbData);

    /// <summary>Copies the key (prefix, then suffix) into a new array.</summary>
    public byte[] KeyToArray()
    {
        var key = new byte[KeyLength];
        Prefix.CopyTo(key);
        Suffix.CopyTo(key.AsSpan(CbPrefix));
        return key;
    }
}
