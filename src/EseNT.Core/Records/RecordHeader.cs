using System.Buffers.Binary;
using EseNT.Core.Exceptions;

namespace EseNT.Core.Records;

/// <summary>
/// Record header, REC::RECHDR (rec.hxx:296-301; record.md 2.1): 4 bytes at the start of every record.
/// <code>
/// 0x00 1 BYTE   fidFixedLastInRec    fid of the last fixed column in the record; 0 = none
/// 0x01 1 BYTE   fidVarLastInRec      fid of the last variable column in the record; 127 = none
/// 0x02 2 USHORT ibEndOfFixedData     end of the fixed area = start of the variable offset table
/// </code>
/// </summary>
public readonly struct RecordHeader
{
    /// <summary>sizeof(RECHDR).</summary>
    public const int Size = 4;

    /// <summary>Decodes the header of a record.</summary>
    /// <param name="record">The record; at least <see cref="Size"/> bytes.</param>
    public RecordHeader(ReadOnlySpan<byte> record)
    {
        if (record.Length < Size)
        {
            throw new EseCorruptException($"record of {record.Length} bytes is shorter than its header");
        }

        FidFixedLastInRec = record[0];
        FidVarLastInRec = record[1];
        IbEndOfFixedData = BinaryPrimitives.ReadUInt16LittleEndian(record[2..]);
    }

    /// <summary>fidFixedLastInRec (0x00).</summary>
    public byte FidFixedLastInRec { get; }

    /// <summary>fidVarLastInRec (0x01).</summary>
    public byte FidVarLastInRec { get; }

    /// <summary>ibEndOfFixedData (0x02).</summary>
    public ushort IbEndOfFixedData { get; }
}