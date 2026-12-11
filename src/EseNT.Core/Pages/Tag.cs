using System.Buffers.Binary;
using EseNT.Core.Enums;

namespace EseNT.Core.Pages;

/// <summary>
/// Tag array entry, CPAGE::TAG (cpage.hxx; page.md 2.3): 4 bytes. Tag <c>itag</c> is at <c>cbPage - 4 * (itag + 1)</c>.
/// <code>
/// +0 2 USHORT cb_      small page: cb = word &amp; 0x1FFF; large page: cb = word &amp; 0x7FFF
/// +2 2 USHORT ib_      small page: ib = word &amp; 0x1FFF, bits 13-15 = node flags; large page: ib = word &amp; 0x7FFF
/// </code>
/// On a large page the node flags are bits 13-15 of the first word of the node itself (TAG::FFlags).
/// </summary>
public readonly struct Tag
{
    /// <summary>sizeof(TAG).</summary>
    public const int Size = 4;

    /// <summary>Decodes a tag.</summary>
    /// <param name="tag">The 4 bytes of the entry.</param>
    /// <param name="small">True for a small page (cbPage &lt;= 0x2000).</param>
    /// <param name="data">The page's data area (the bytes after the header); a large page keeps the node flags there.</param>
    public Tag(ReadOnlySpan<byte> tag, bool small, ReadOnlySpan<byte> data)
    {
        ushort cbWord = BinaryPrimitives.ReadUInt16LittleEndian(tag);
        ushort ibWord = BinaryPrimitives.ReadUInt16LittleEndian(tag[2..]);
        ushort mask = small ? (ushort)0x1FFF : (ushort)0x7FFF;
        Cb = (ushort)(cbWord & mask);
        Ib = (ushort)(ibWord & mask);
        if (small)
        {
            Flags = (NodeFlags)(ibWord >> 13);
        }
        else if (Cb >= 2 && Ib + 2 <= data.Length)
        {
            Flags = (NodeFlags)(BinaryPrimitives.ReadUInt16LittleEndian(data[Ib..]) >> 13);
        }
    }

    /// <summary>cb: length of the tag's bytes.</summary>
    public ushort Cb { get; }

    /// <summary>ib: offset of the tag's bytes in the data area (page + header size + ib).</summary>
    public ushort Ib { get; }

    /// <summary>The node flags stored with the tag (small page) or in the node's first word (large page).</summary>
    public NodeFlags Flags { get; }
}