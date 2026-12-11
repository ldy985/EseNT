using System.Buffers.Binary;
using EseNT.Core.Exceptions;

namespace EseNT.Core.Pages;

/// <summary>
/// Page header of a large page (16K, 32K), PGHDR2 (cpage.hxx; page.md 2.2): 80 bytes, packed, little-endian. It is a PGHDR
/// followed by:
/// <code>
/// 0x28 8  XECHECKSUM rgChecksum[0]     checksum of block 1
/// 0x30 8  XECHECKSUM rgChecksum[1]     checksum of block 2
/// 0x38 8  XECHECKSUM rgChecksum[2]     checksum of block 3
/// 0x40 4  PGNO       pgno
/// 0x44 12 CHAR       rgbReserved[12]
/// </code>
/// </summary>
public sealed class PageHeader2 : PageHeader
{
    /// <summary>sizeof(PGHDR2).</summary>
    public new const int Size = 80;

    /// <summary>Decodes a PGHDR2 from the start of a page.</summary>
    /// <param name="page">The page bytes; at least <see cref="Size"/>.</param>
    public PageHeader2(ReadOnlySpan<byte> page)
        : base(page)
    {
        if (page.Length < Size)
        {
            throw new EseCorruptException($"page of {page.Length} bytes is shorter than its header");
        }

        Checksum1 = BinaryPrimitives.ReadUInt64LittleEndian(page[0x28..]);
        Checksum2 = BinaryPrimitives.ReadUInt64LittleEndian(page[0x30..]);
        Checksum3 = BinaryPrimitives.ReadUInt64LittleEndian(page[0x38..]);
        Pgno = BinaryPrimitives.ReadUInt32LittleEndian(page[0x40..]);
        Reserved = new UInt128(BinaryPrimitives.ReadUInt32LittleEndian(page[0x4C..]), BinaryPrimitives.ReadUInt64LittleEndian(page[0x44..]));
    }

    /// <summary>rgChecksum[0] (0x28): checksum of the second block of the page.</summary>
    public ulong Checksum1 { get; }

    /// <summary>rgChecksum[1] (0x30): checksum of the third block.</summary>
    public ulong Checksum2 { get; }

    /// <summary>rgChecksum[2] (0x38): checksum of the fourth block.</summary>
    public ulong Checksum3 { get; }

    /// <summary>pgno (0x40): this page's number; the engine fails with -1118 when it differs from the page read.</summary>
    public uint Pgno { get; }

    /// <summary>rgbReserved (0x44, 12 bytes), as a little-endian number.</summary>
    public UInt128 Reserved { get; }
}