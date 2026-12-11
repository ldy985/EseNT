using System.Buffers.Binary;
using System.Numerics;
using EseNT.Core.Enums;
using EseNT.Core.Pages;

namespace EseNT.Core.Storage;

/// <summary>
/// Checksums for database headers and pages.
/// Spec: dbheader.md 4.1 (header, old format), page.md 4.4 (old XOR32), 4.5 (new ECC+XOR), 4.6 (whole page), 4.7 (verify).
/// </summary>
public static class EseChecksum
{
    /// <summary>XOR seed of both the old and the new checksum formats (page.md 4.4, 4.5 uses the same seed in 4.4 only).</summary>
    public const uint OldSeed = 0x89ABCDEF;

    /// <summary>
    /// Old-format XOR32 over dwords 1..n-1 with seed 0x89ABCDEF; dword 0 (the stored value) is excluded.
    /// Used for database headers (dbheader.md 4.1) and for old-format pages (page.md 4.4).
    /// </summary>
    public static uint OldXor(ReadOnlySpan<byte> buffer)
    {
        uint x = OldSeed;
        for (int i = 4; i + 4 <= buffer.Length; i += 4)
        {
            x ^= BinaryPrimitives.ReadUInt32LittleEndian(buffer[i..]);
        }

        return x;
    }

    /// <summary>
    /// Scalar ECC+XOR checksum over one block (page.md 4.5, ChecksumNewFormat64Bit). Returns
    /// (ECC &lt;&lt; 32) | (XOR ^ pgno). When <paramref name="headerBlock"/> is set, dwords 0 and 1 (the stored checksum) are skipped.
    /// </summary>
    public static ulong NewBlock(ReadOnlySpan<byte> block, uint pgno, bool headerBlock)
    {
        int n = block.Length / 4;
        int start = headerBlock ? 2 : 0;
        uint mask = unchecked((uint)(n - 1));
        uint xor = 0, a = 0, b = 0;
        for (int i = start; i < n; i++)
        {
            uint w = BinaryPrimitives.ReadUInt32LittleEndian(block[(i * 4)..]);
            xor ^= w;
            uint parity = (BitOperations.PopCount(w) & 1) != 0 ? 0xFFFFFFFFu : 0u;
            uint idx = (uint)i;
            a ^= idx & parity;
            b ^= ~idx & parity;
        }

        uint v4 = 0, v15 = 0;
        for (int bit = 0; bit < 32; bit++)
        {
            if (((xor >> bit) & 1) != 0)
            {
                v4 ^= (uint)bit;
                v15 ^= unchecked((uint)~bit);
            }
        }

        uint x = ((b & mask) << 5) | (v15 & 0x1F);
        uint y = (x << 11) | (a & mask);
        uint ecc = (y << 5) | (v4 & 0x1F);
        return ((ulong)ecc << 32) | (ulong)(xor ^ pgno);
    }

    /// <summary>
    /// Single-bit error correction exactly as the engine does it (checksumu.cxx TryFixPage / FTryFixBlock, checksum.cxx
    /// FECCErrorIsCorrectable / IbitCorrupted; called from cpage.cxx ErrValidatePage when the checksum differs). Only pages
    /// with the new checksum format flag (0x2000 at 0x24) are eligible. The page is divided into checksum blocks (one block
    /// for pages up to 8 KiB; for large pages a header block plus up to three data blocks of 4 KiB (16 KiB pages) or 8 KiB
    /// (32 KiB pages)). A block is "correctable" when the ECC difference locates one bit (page.md 4.8) and the XOR difference
    /// has exactly one bit set. If every differing block is correctable, the located bits are flipped in
    /// <paramref name="page"/> (in memory, never the file) and the whole page is verified again; the result must verify.
    /// </summary>
    /// <param name="page">Page bytes; modified only when the method returns true.</param>
    /// <param name="pgno">Page number.</param>
    /// <param name="pageSize">Page size in bytes.</param>
    /// <param name="firstBit">Bit offset (from the page start) of the first corrected bit.</param>
    /// <param name="count">Number of bits corrected (one per damaged block).</param>
    /// <param name="reason">Why correction was not possible.</param>
    /// <returns>True when the page was corrected and now verifies.</returns>
    public static bool TryCorrectPage(Span<byte> page, uint pgno, int pageSize, out int firstBit, out int count, out string? reason)
    {
        firstBit = -1;
        count = 0;
        reason = null;
        var flags = (PageFlags)BinaryPrimitives.ReadUInt32LittleEndian(page[0x24..]);
        // Flag clear: the engine (ErrValidatePage, 18004D6D0 near 18004DE0B) still computes the NEW-format checksum of the page and
        // runs the single-bit fixer against it, so a cleared format-flag bit itself is correctable (measured: review_ecc4k_flagbit,
        // pages 4 and 31). With the flag set the flag bit is never flipped (checksumu.cxx:632-634).
        bool flagClear = !flags.HasFlag(PageFlags.NewChecksumFormat);
        bool small = pageSize <= 0x2000;
        int cbBlock = small ? pageSize : (pageSize <= 0x4000 ? 0x1000 : 0x2000);
        int nBlocks = small ? 1 : pageSize / cbBlock;
        if (nBlocks > 4)
        {
            reason = "unsupported page size for ECC correction";
            return false;
        }

        var expected = new ulong[nBlocks];
        var actual = new ulong[nBlocks];
        for (int i = 0; i < nBlocks; i++)
        {
            expected[i] = i == 0
                ? BinaryPrimitives.ReadUInt64LittleEndian(page)
                : BinaryPrimitives.ReadUInt64LittleEndian(page[(40 + 8 * (i - 1))..]);
            actual[i] = NewBlock(page.Slice(i * cbBlock, cbBlock), pgno, headerBlock: i == 0);
        }

        // rgibitCorrupted[0] is the bit that must NOT be flipped: the new-format flag itself (IbitNewChecksumFormatFlag = 9*32+13).
        const int formatFlagBit = (9 * 32) + 13;
        var flips = new List<int>();
        for (int i = 0; i < nBlocks; i++)
        {
            if (expected[i] == actual[i])
            {
                continue;
            }

            uint dwEcc = unchecked((uint)(actual[i] >> 32) ^ (uint)(expected[i] >> 32));
            uint mask = (uint)((cbBlock << 3) - 1);
            uint x = ((dwEcc >> 16) ^ dwEcc) & mask;
            uint dwXor = unchecked((uint)actual[i] ^ (uint)expected[i]);
            bool correctable = x == mask && BitOperations.PopCount(dwXor) == 1;
            uint ibit = dwEcc & 0xFFFF;
            if (!correctable || ibit / 8 >= (uint)cbBlock || (i == 0 && ibit == formatFlagBit && !flagClear) || ibit >= (uint)(8 * cbBlock))
            {
                reason = $"checksum block {i}: error is not a correctable single-bit error";
                return false;
            }

            int abs = (int)ibit + (8 * i * cbBlock);
            if (flips.Count == 0)
            {
                // A correctable error inside the stored checksums of a large page's header block also changes what the other
                // blocks are expected to hold: the engine flips the same bit in its local copy of the expected checksums.
                const int ibitStart = 8 * 40;
                const int ibitLength = 64;
                if (!small && i == 0 && abs >= ibitStart && abs < ibitStart + (ibitLength * 3))
                {
                    int rel = abs - ibitStart;
                    expected[1 + (rel / 64)] ^= 1UL << (rel % 64);
                }
            }

            flips.Add(abs);
        }

        if (flips.Count == 0)
        {
            reason = "checksum matches; nothing to correct";
            return false;
        }

        var copy = page.ToArray();
        foreach (int abs in flips)
        {
            copy[abs / 8] ^= (byte)(1 << (abs % 8));
        }

        if (!VerifyPage(copy, pgno, pageSize, out string? why))
        {
            reason = "page still fails verification after the single-bit correction: " + why;
            return false;
        }

        copy.CopyTo(page);
        firstBit = flips[0];
        count = flips.Count;
        return true;
    }

    /// <summary>
    /// Verifies a database page (pagetype 19, page.md 4.6-4.7). Pages that are all zero are not checked here;
    /// callers test uninitialized pages first.
    /// </summary>
    /// <param name="page">Full page, pageSize bytes.</param>
    /// <param name="pgno">Expected pgno.</param>
    /// <param name="pageSize">Page size in bytes.</param>
    /// <param name="reason">Explanation when false.</param>
    public static bool VerifyPage(ReadOnlySpan<byte> page, uint pgno, int pageSize, out string? reason)
    {
        reason = null;
        var flags = (PageFlags)BinaryPrimitives.ReadUInt32LittleEndian(page[0x24..]);
        bool newFormat = flags.HasFlag(PageFlags.NewChecksumFormat);

        if (!newFormat)
        {
            ulong expected = BinaryPrimitives.ReadUInt64LittleEndian(page);
            ulong actual = ((ulong)pgno << 32) | OldXor(page);
            if (expected != actual)
            {
                reason = $"old-format checksum expected {expected:X16} actual {actual:X16}";
                return false;
            }

            return true;
        }

        if (pageSize <= 0x2000)
        {
            ulong expected = BinaryPrimitives.ReadUInt64LittleEndian(page);
            ulong actual = NewBlock(page[..pageSize], pgno, headerBlock: true);
            if (expected != actual)
            {
                reason = $"checksum expected {expected:X16} actual {actual:X16}";
                return false;
            }

            return true;
        }

        // Large page: blocks 1..3 are stored at offsets 40, 48, 56 and checked first (page.md 4.6).
        int blk = pageSize <= 0x4000 ? 0x1000 : 0x2000;
        for (int k = 1; k <= 3 && k * blk + blk <= pageSize; k++)
        {
            ulong stored = BinaryPrimitives.ReadUInt64LittleEndian(page[(40 + 8 * (k - 1))..]);
            ulong computed = NewBlock(page.Slice(k * blk, blk), pgno, headerBlock: false);
            if (stored != computed)
            {
                reason = $"large-page block {k} checksum expected {stored:X16} actual {computed:X16}";
                return false;
            }
        }

        {
            ulong stored = BinaryPrimitives.ReadUInt64LittleEndian(page);
            ulong computed = NewBlock(page[..blk], pgno, headerBlock: true);
            if (stored != computed)
            {
                reason = $"large-page header block checksum expected {stored:X16} actual {computed:X16}";
                return false;
            }
        }

        return true;
    }
}