using EseNT.Core.Enums;
using EseNT.Core.Exceptions;

namespace EseNT.Core.Redo.Internal;

/// <summary>ReplaceD diff stream application (logrecords.md 5.2, 6.1; redo.md 5.4).</summary>
internal static class ReplayDiff
{
    /// <summary>ibOffsetMask of DIFFHDR (logapi.hxx:20): the offset bits of the header word.</summary>
    private const int DiffIbMask = 0x1FFF;

    /// <summary>
    /// Applies the diff stream to <paramref name="old"/>. Header: DIFFHDR (2 bytes, ib in bits 0-12, 0x2000 same length,
    /// 0x4000 insert, 0x8000 two-byte lengths) or DIFFHDR2 (3 bytes: ib u16, flags 0x20 same length, 0x40 insert, 0x80
    /// two-byte lengths) when <paramref name="diff2"/> is set. Each entry copies unchanged old bytes up to ib, then new bytes.
    /// </summary>
    public static byte[] Apply(byte[] old, ReadOnlySpan<byte> diff, bool diff2, int cbNewData)
    {
        var result = new List<byte>(cbNewData);
        int oldPos = 0;
        int p = 0;
        while (p < diff.Length)
        {
            if (p + (diff2 ? 3 : 2) > diff.Length)
            {
                throw new EseCorruptException("ReplaceD: diff header beyond the diff stream");
            }

            int ib;
            bool sameLen, insert, twoBytes;
            if (!diff2)
            {
                int h = diff[p] | (diff[p + 1] << 8);
                var hf = (DiffHdrFlags)h;
                ib = h & DiffIbMask;
                sameLen = hf.HasFlag(DiffHdrFlags.ReplaceWithSameLength);
                insert = hf.HasFlag(DiffHdrFlags.Insert);
                twoBytes = hf.HasFlag(DiffHdrFlags.UseTwoBytesForDataLength);
                p += 2;
            }
            else
            {
                ib = diff[p] | (diff[p + 1] << 8);
                var flags = (DiffHdr2Flags)diff[p + 2];
                sameLen = flags.HasFlag(DiffHdr2Flags.ReplaceWithSameLength);
                insert = flags.HasFlag(DiffHdr2Flags.Insert);
                twoBytes = flags.HasFlag(DiffHdr2Flags.UseTwoBytesForDataLength);
                p += 3;
            }

            if (ib < oldPos || ib > old.Length)
            {
                throw new EseCorruptException($"ReplaceD: offset {ib} outside old data (oldPos {oldPos}, length {old.Length})");
            }

            for (int i = oldPos; i < ib; i++)
            {
                result.Add(old[i]);
            }

            oldPos = ib;
            int cbNew = ReadLen(diff, ref p, twoBytes);
            int cbOld = 0;
            if (!insert)
            {
                cbOld = sameLen ? cbNew : ReadLen(diff, ref p, twoBytes);
            }

            if (p + cbNew > diff.Length)
            {
                throw new EseCorruptException("ReplaceD: new bytes beyond diff stream");
            }

            for (int i = 0; i < cbNew; i++)
            {
                result.Add(diff[p + i]);
            }

            p += cbNew;
            oldPos += cbOld;
            if (oldPos > old.Length)
            {
                throw new EseCorruptException("ReplaceD: replaced bytes beyond old data");
            }
        }

        for (int i = oldPos; i < old.Length; i++)
        {
            result.Add(old[i]);
        }

        if (result.Count != cbNewData)
        {
            throw new EseCorruptException($"ReplaceD: produced {result.Count} bytes, record says {cbNewData}");
        }

        return result.ToArray();
    }

    private static int ReadLen(ReadOnlySpan<byte> diff, ref int p, bool twoBytes)
    {
        if (p + (twoBytes ? 2 : 1) > diff.Length)
        {
            throw new EseCorruptException("ReplaceD: length field beyond the diff stream");
        }

        if (twoBytes)
        {
            int v = diff[p] | (diff[p + 1] << 8);
            p += 2;
            return v;
        }

        return diff[p++];
    }
}