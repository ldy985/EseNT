using System.Buffers.Binary;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;

namespace EseNT.Core.Values;

/// <summary>
/// Decompression of stored compressed values and LV chunks. Spec: compression.md 2.1 (stored form), 2.2 (7-bit header
/// bit count), 4.1 (dispatch), 4.2-4.3 (7-bit), 4.4 (XPRESS plain LZ77 DIRECT2), 4.5 (LZ4 block), 4.6 (scrub).
/// Implemented in managed code; no native decompression is called. Reads what esent.dll 10.0.26100 reads: 7-bit ASCII,
/// 7-bit Unicode, XPRESS and LZ4. Like the engine it has no plain bytes for a scrub marker and refuses XPRESS9 and
/// XPRESS10 (written only by other builds of the engine).
/// </summary>
public static class EseCompression
{
    /// <summary>Decompresses a stored value whose first byte is the compression header (compression.md 2.1) into a new array.</summary>
    /// <param name="stored">Stored bytes including the header byte.</param>
    public static byte[] Decompress(ReadOnlySpan<byte> stored)
    {
        byte[] plain = new byte[GetDecompressedSize(stored)];
        Decode(stored, plain);
        return plain;
    }

    /// <summary>Decompresses a stored value into <paramref name="destination"/> and returns the number of bytes written.</summary>
    /// <param name="stored">Stored bytes including the header byte.</param>
    /// <param name="destination">Receives the plain bytes; at least <see cref="GetDecompressedSize"/> bytes.</param>
    /// <exception cref="ArgumentException"><paramref name="destination"/> is smaller than the plain value.</exception>
    public static int Decompress(ReadOnlySpan<byte> stored, Span<byte> destination)
    {
        int size = GetDecompressedSize(stored);
        if (destination.Length < size)
        {
            throw new ArgumentException($"destination holds {destination.Length} bytes; the value has {size}", nameof(destination));
        }

        Decode(stored, destination[..size]);
        return size;
    }

    /// <summary>
    /// The size of the plain value, from the header alone: the engine answers the same question when it is called without an
    /// output buffer (compression.md 4.1). 7-bit: the number of 7-bit groups; XPRESS and LZ4: the 16-bit size after the header.
    /// </summary>
    /// <param name="stored">Stored bytes including the header byte.</param>
    public static int GetDecompressedSize(ReadOnlySpan<byte> stored)
    {
        if (stored.Length < 1)
        {
            throw new EseCorruptException("compressed value is empty");
        }

        var scheme = (CompressionScheme)(stored[0] >> 3);
        return scheme switch
        {
            CompressionScheme.SevenBitAscii => SevenBitCount(stored),
            CompressionScheme.SevenBitUnicode => 2 * SevenBitCount(stored),
            CompressionScheme.Xpress => SizeAfterHeader(stored, "XPRESS"),
            // ErrDecompressScrub_ (compression.cxx:2350): a scrubbed chunk has no data; the engine returns 0 bytes and
            // wrnRECCompressionScrubDetected (420). It scrubs only orphaned long-value chunks, so a scrubbed chunk in a
            // value that a record refers to is what its checker reports as JET_errDatabaseCorrupted (lv.cxx:6651).
            CompressionScheme.Scrub => throw new EseCorruptException("scrubbed data (wrnRECCompressionScrubDetected) in a value that is still referenced"),
            CompressionScheme.Lz4 => SizeAfterHeader(stored, "LZ4"),
            // esent.dll 10.0.26100 has no decoder for these and fails with JET_errDecompressionFailed (-1620), as it
            // does for scheme 0 and any other value (ErrPKIDecompressData).
            CompressionScheme.Xpress9 or CompressionScheme.Xpress10 =>
                throw new EseUnsupportedException($"compression scheme {scheme} is not read by esent.dll (JET_errDecompressionFailed)"),
            _ => throw new EseCorruptException($"compression scheme {(byte)scheme} does not exist (JET_errDecompressionFailed)"),
        };
    }

    /// <summary>Decodes a value whose scheme and size <see cref="GetDecompressedSize"/> has accepted; <paramref name="output"/> has that size.</summary>
    private static void Decode(ReadOnlySpan<byte> stored, Span<byte> output)
    {
        switch ((CompressionScheme)(stored[0] >> 3))
        {
            case CompressionScheme.SevenBitAscii:
                Decode7Bit(stored, output, unicode: false);
                break;
            case CompressionScheme.SevenBitUnicode:
                Decode7Bit(stored, output, unicode: true);
                break;
            case CompressionScheme.Xpress:
                DecodeXpress(stored, output);
                break;
            default:
                DecodeLz4(stored, output);
                break;
        }
    }

    /// <summary>Number of 7-bit groups in a 7-bit value (compression.md 2.2): the header's low 3 bits count the bits of the last byte.</summary>
    private static int SevenBitCount(ReadOnlySpan<byte> s)
    {
        if (s.Length < 2)
        {
            throw new EseCorruptException("7-bit value shorter than its header and one data byte");
        }

        int f = (s[0] & 7) + 1;
        long nbits = (long)(s.Length - 2) * 8 + f;
        if (nbits % 7 != 0)
        {
            throw new EseCorruptException("7-bit stream bit count is not a multiple of 7");
        }

        return (int)(nbits / 7);
    }

    /// <summary>The 16-bit plain size of an XPRESS or LZ4 value (stored[1..3]).</summary>
    private static int SizeAfterHeader(ReadOnlySpan<byte> s, string scheme)
    {
        if (s.Length < 3)
        {
            throw new EseCorruptException($"{scheme} value shorter than its 3-byte header");
        }

        return BinaryPrimitives.ReadUInt16LittleEndian(s[1..]);
    }

    /// <summary>7-bit ASCII (scheme 1) and 7-bit Unicode (scheme 2), compression.md 4.2-4.3.</summary>
    private static void Decode7Bit(ReadOnlySpan<byte> s, Span<byte> output, bool unicode)
    {
        int n = unicode ? output.Length / 2 : output.Length;
        ulong acc = 0;
        int have = 0;
        int ip = 1;
        int op = 0;
        for (int i = 0; i < n; i++)
        {
            while (have < 7)
            {
                acc |= (ulong)s[ip++] << have;
                have += 8;
            }

            byte c = (byte)(acc & 0x7F);
            acc >>= 7;
            have -= 7;
            output[op++] = c;
            if (unicode)
            {
                output[op++] = 0;
            }
        }
    }

    /// <summary>XPRESS plain LZ77 (scheme 3), compression.md 4.4 (DIRECT2 constants).</summary>
    private static void DecodeXpress(ReadOnlySpan<byte> s, Span<byte> output)
    {
        int size = output.Length;
        var payload = s[3..];
        int op = 0;
        int ip = 0;
        uint flags = 0;
        int nflags = 0;
        int pendingNibble = -1;

        while (op < size)
        {
            if (nflags == 0)
            {
                flags = BinaryPrimitives.ReadUInt32LittleEndian(Need(payload, ip, 4));
                ip += 4;
                nflags = 32;
            }

            bool isMatch = (flags & 0x8000_0000u) != 0;
            flags <<= 1;
            nflags--;

            if (!isMatch)
            {
                output[op++] = Need(payload, ip, 1)[0];
                ip++;
                continue;
            }

            ushort w = BinaryPrimitives.ReadUInt16LittleEndian(Need(payload, ip, 2));
            ip += 2;
            int dist = (w >> 3) + 1;
            int ln = w & 7;
            int length;
            if (ln != 7)
            {
                length = ln + 3;
            }
            else
            {
                int nib;
                if (pendingNibble < 0)
                {
                    nib = Need(payload, ip, 1)[0] & 0x0F;
                    pendingNibble = ip;
                    ip++;
                }
                else
                {
                    nib = payload[pendingNibble] >> 4;
                    pendingNibble = -1;
                }

                if (nib == 15)
                {
                    byte b = Need(payload, ip, 1)[0];
                    ip++;
                    if (b == 255)
                    {
                        length = BinaryPrimitives.ReadUInt16LittleEndian(Need(payload, ip, 2)) + 3;
                        ip += 2;
                    }
                    else
                    {
                        length = b + 25;
                    }
                }
                else
                {
                    length = nib + 10;
                }
            }

            if (dist > op)
            {
                throw new EseCorruptException("XPRESS match distance beyond output start");
            }

            int src = op - dist;
            for (int k = 0; k < length && op < size; k++)
            {
                output[op++] = output[src++];
            }
        }
    }

    /// <summary>LZ4 block (scheme 7), compression.md 4.5: payload is stored[3..], output size is u16 at stored[1].</summary>
    private static void DecodeLz4(ReadOnlySpan<byte> s, Span<byte> dst)
    {
        int size = dst.Length;
        var src = s[3..];
        int ip = 0;
        int op = 0;
        while (ip < src.Length)
        {
            byte token = src[ip++];
            int lit = token >> 4;
            if (lit == 15)
            {
                byte b;
                do
                {
                    b = Need(src, ip, 1)[0];
                    ip++;
                    lit += b;
                }
                while (b == 255);
            }

            if (ip + lit > src.Length || op + lit > size)
            {
                throw new EseCorruptException("LZ4 literal run out of bounds");
            }

            src.Slice(ip, lit).CopyTo(dst[op..]);
            ip += lit;
            op += lit;
            if (ip >= src.Length)
            {
                break;
            }

            int offset = BinaryPrimitives.ReadUInt16LittleEndian(Need(src, ip, 2));
            ip += 2;
            int matchLen = token & 0x0F;
            if (matchLen == 15)
            {
                byte b;
                do
                {
                    b = Need(src, ip, 1)[0];
                    ip++;
                    matchLen += b;
                }
                while (b == 255);
            }

            matchLen += 4;
            if (offset == 0 || offset > op || op + matchLen > size)
            {
                throw new EseCorruptException("LZ4 match out of bounds");
            }

            int from = op - offset;
            for (int k = 0; k < matchLen; k++)
            {
                dst[op++] = dst[from++];
            }
        }

        if (op != size)
        {
            throw new EseCorruptException($"LZ4 produced {op} bytes, expected {size}");
        }
    }

    private static ReadOnlySpan<byte> Need(ReadOnlySpan<byte> s, int offset, int count)
    {
        if (offset < 0 || offset + count > s.Length)
        {
            throw new EseCorruptException("compressed stream ends early");
        }

        return s.Slice(offset, count);
    }
}