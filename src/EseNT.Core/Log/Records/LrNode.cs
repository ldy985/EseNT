using System.Buffers.Binary;

namespace EseNT.Core.Log.Records;

/// <summary>
/// Common start of every node operation record, LRNODE_ (logapi.hxx:425): 44 bytes.
/// <code>
/// +0x00 32 LRPAGE_
/// +0x20  4 RCEID  le_rceid       names the version record for a later Undo or UndoInfo
/// +0x24  4 PGNO   le_pgnoFDP
/// +0x28  4 OBJID  le_objidFDP
/// </code>
/// </summary>
public readonly struct LrNode
{
    /// <summary>sizeof(LRNODE_).</summary>
    public const int Size = 44;

    /// <summary>Decodes the first <see cref="Size"/> bytes of a record.</summary>
    /// <param name="record">The record, starting at lrtyp.</param>
    public LrNode(ReadOnlySpan<byte> record)
    {
        Page = new LrPage(record);
        Rceid = BinaryPrimitives.ReadUInt32LittleEndian(record[0x20..]);
        PgnoFdp = BinaryPrimitives.ReadUInt32LittleEndian(record[0x24..]);
        ObjidFdp = BinaryPrimitives.ReadUInt32LittleEndian(record[0x28..]);
    }

    /// <summary>LRPAGE_ (0x00).</summary>
    public LrPage Page { get; }

    /// <summary>le_rceid (0x20).</summary>
    public uint Rceid { get; }

    /// <summary>le_pgnoFDP (0x24).</summary>
    public uint PgnoFdp { get; }

    /// <summary>le_objidFDP (0x28).</summary>
    public uint ObjidFdp { get; }
}
