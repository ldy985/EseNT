using System.Buffers.Binary;
using System.Numerics;
using EseNT.Core.Enums;

namespace EseNT.Core.Log.Internal;

/// <summary>
/// Log segment checksums (logfile.md 4.1-4.3). Byte 37 bit 0x20 selects the 64-bit ECC form (pgno = isec, dwords 0 and 1
/// treated as zero); otherwise the legacy form (pgno &lt;&lt; 32) | ChecksumOldFormat.
/// </summary>
internal static class LogChecksum
{
    /// <summary>Stored 64-bit checksum recomputed for a 4096-byte sector (ECC form when byte 37 has 0x20).</summary>
    public static ulong Compute(ReadOnlySpan<byte> sector, uint pgno)
    {
        // LGSEGHDR.fFlags at offset 36 (_logstream.hxx:17) shares the page flag bit fPageNewChecksumFormat (0x2000), which is bit 0x20 of byte 37.
        var segFlags = (PageFlags)BinaryPrimitives.ReadUInt32LittleEndian(sector[36..]);
        return segFlags.HasFlag(PageFlags.NewChecksumFormat) ? Ecc(sector, pgno) : Legacy(sector, pgno);
    }

    /// <summary>Legacy 32-bit checksum (logfile.md 4.1), returned as (pgno &lt;&lt; 32) | checksum32 (4.3).</summary>
    public static ulong Legacy(ReadOnlySpan<byte> sector, uint pgno)
    {
        uint x = 0x89ABCDEF;
        for (int i = 4; i + 4 <= sector.Length; i += 4)
        {
            x ^= BinaryPrimitives.ReadUInt32LittleEndian(sector[i..]);
        }

        return ((ulong)pgno << 32) | x;
    }

    /// <summary>64-bit ECC checksum (logfile.md 4.2, ChecksumNewFormat with fHeaderBlock = TRUE).</summary>
    public static ulong Ecc(ReadOnlySpan<byte> sector, uint pgno)
    {
        Span<uint> d = stackalloc uint[1024];
        for (int i = 0; i < 1024; i++)
        {
            d[i] = BinaryPrimitives.ReadUInt32LittleEndian(sector[(4 * i)..]);
        }

        d[0] = 0;
        d[1] = 0;
        uint p = 0, p0 = 0, p1 = 0, p2 = 0, p3 = 0;
        uint idxp = 0xFF800000;
        for (int i = 0; i < 1024; i += 8)
        {
            p0 ^= d[i + 0];
            p1 ^= d[i + 1];
            p2 ^= d[i + 2];
            p3 ^= d[i + 3];
            p ^= idxp & Parity(d[i + 0] ^ d[i + 1] ^ d[i + 2] ^ d[i + 3]);
            idxp = unchecked(idxp + 0xFF800080);
            p0 ^= d[i + 4];
            p1 ^= d[i + 5];
            p2 ^= d[i + 6];
            p3 ^= d[i + 7];
            p ^= idxp & Parity(d[i + 4] ^ d[i + 5] ^ d[i + 6] ^ d[i + 7]);
            idxp = unchecked(idxp + 0xFF800080);
        }

        p |= 0x00400000 & Parity(p0 ^ p1);
        p |= 0x00000040 & Parity(p2 ^ p3);
        uint r0 = p0 ^ p2;
        uint r1 = p1 ^ p3;
        p |= 0x00200000 & Parity(r0);
        p |= 0x00000020 & Parity(r1);
        uint r2 = r0 ^ r1;
        uint r = 0;
        uint idxr = 0xFFFF0000;
        for (int b = 0; b < 32; b++)
        {
            if ((r2 & (1u << b)) != 0)
            {
                r ^= idxr;
            }

            idxr = unchecked(idxr + 0xFFFF0001);
        }

        const uint mask = 0x7FFFFFFF;
        uint ecc = (p & 0xFFE0FFE0u & mask) | (r & 0x001F001Fu);
        return ((ulong)ecc << 32) | (r2 ^ pgno);
    }

    private static uint Parity(uint x) => BitOperations.PopCount(x) % 2 == 1 ? 0xFFFFFFFFu : 0u;
}