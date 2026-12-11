using System.Buffers.Binary;

namespace EseNT.Core.Log.Records;

/// <summary>
/// SetExternalHeader (lrtyp 38), LRSETEXTERNALHEADER (logapi.hxx:855): 46 bytes, then the new external header.
/// <code>
/// +0x00 44 LRNODE_
/// +0x2C  2 USHORT mle_cbData
/// +0x2E    data (cbData): the new content of tag 0
/// </code>
/// The span points into the record and is valid as long as it is.
/// </summary>
public readonly ref struct LrSetExternalHeader
{
    /// <summary>sizeof(LRSETEXTERNALHEADER).</summary>
    public const int Size = 46;

    private readonly ReadOnlySpan<byte> _record;

    /// <summary>Decodes the fixed part of the record.</summary>
    /// <param name="record">The whole record, starting at lrtyp.</param>
    public LrSetExternalHeader(ReadOnlySpan<byte> record)
    {
        _record = record;
        Node = new LrNode(record);
        CbData = BinaryPrimitives.ReadUInt16LittleEndian(record[0x2C..]);
    }

    /// <summary>LRNODE_ (0x00).</summary>
    public LrNode Node { get; }

    /// <summary>mle_cbData (0x2C).</summary>
    public ushort CbData { get; }

    /// <summary>Length of the record: the fixed part and the data.</summary>
    public int Length => Size + CbData;

    /// <summary>The new external header.</summary>
    public ReadOnlySpan<byte> Data => _record.Slice(Size, CbData);
}
