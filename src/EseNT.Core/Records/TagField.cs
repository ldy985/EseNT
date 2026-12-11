using System.Buffers.Binary;
using EseNT.Core.Enums;

namespace EseNT.Core.Records;

/// <summary>
/// Entry of a record's tagged-column array, TAGFLD (tagfld.hxx:174-246; record.md 2.6): 4 bytes.
/// <code>
/// +0 2 USHORT fid      fid of the tagged column (256 and up)
/// +2 2 USHORT ib       small page: offset = word &amp; 0x1FFF, bits 13-15 = flags; large page: offset = word &amp; 0x7FFF, bit 15 = fDerived
/// </code>
/// The offset counts from the start of the array.
/// </summary>
public readonly struct TagField
{
    /// <summary>sizeof(TAGFLD).</summary>
    public const int Size = 4;

    /// <summary>Decodes a TAGFLD.</summary>
    /// <param name="tagfld">The 4 bytes of the entry.</param>
    /// <param name="small">True for a small page (cbPage &lt;= 0x2000); it decides which bits of the second word are flags.</param>
    public TagField(ReadOnlySpan<byte> tagfld, bool small)
    {
        Fid = BinaryPrimitives.ReadUInt16LittleEndian(tagfld);
        ushort word = BinaryPrimitives.ReadUInt16LittleEndian(tagfld[2..]);
        ushort mask = small ? (ushort)0x1FFF : (ushort)0x7FFF;
        Ib = (ushort)(word & mask);
        Flags = (TagfldFlags)(word & ~mask);
    }

    /// <summary>fid (+0).</summary>
    public ushort Fid { get; }

    /// <summary>ib (+2, masked): offset of the value from the start of the TAGFLD array.</summary>
    public ushort Ib { get; }

    /// <summary>The flag bits of the ib word; a large page has only fDerived there.</summary>
    public TagfldFlags Flags { get; }
}