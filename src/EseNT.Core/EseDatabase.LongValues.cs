using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using EseNT.Core.BTree;
using EseNT.Core.Diagnostics;
using EseNT.Core.Diagnostics.Internal;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using EseNT.Core.Keys;
using EseNT.Core.Pages;
using EseNT.Core.Records;
using EseNT.Core.Schema;
using EseNT.Core.Storage;
using EseNT.Core.Values;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using EseLog = EseNT.Core.Diagnostics.Internal.EseLog;

namespace EseNT.Core;

public sealed partial class EseDatabase
{
    /// <summary>
    /// Finds the LVROOT of a separated long value by key (BE LID, 4 or 8 bytes; longvalue.md 4.4), validates it and returns
    /// ulSize. The cursor is left on the root: the chunks follow it in offset order.
    /// </summary>
    /// <param name="table">Owning table (its LV tree and LVChunkMax are used).</param>
    /// <param name="lidKey">Big-endian LID bytes (4 for LID32, 8 for LID64, longvalue.md 2.2).</param>
    /// <param name="chunkSize">The table's LV chunk size.</param>
    /// <param name="cursor">Cursor on the LV tree, positioned on the root.</param>
    internal uint OpenLvRoot(TableDef table, byte[] lidKey, out uint chunkSize, out BTreeCursor cursor)
    {
        ThrowIfDisposed();
        if (table.LvPgnoFdp == 0)
        {
            throw new EseCorruptException($"table {table.Name} has a separated value but no LV tree in the catalog");
        }

        chunkSize = ChunkSize(table);
        cursor = new BTreeCursor(this, table.LvPgnoFdp, table.LvObjid, expectLongValue: true);
        if (!cursor.Seek(lidKey))
        {
            throw new EseCorruptException($"table {table.Name}: LV root for LID {Convert.ToHexString(lidKey)} not found");
        }

        var root = new LvRoot(cursor.Data);
        uint refCount = root.Reference;
        uint size = root.UlSize;
        LvRootFlags fFlags = root.Flags;
        if (fFlags.HasFlag(LvRootFlags.Encrypted))
        {
            throw new EseUnsupportedException("encrypted long value (LVROOT2 fLVEncrypted); refused");
        }

        if (fFlags != 0)
        {
            throw new EseUnsupportedException($"LVROOT2 flags 0x{(byte)fFlags:X2} have unknown bits (only 0x01 = encrypted is defined)");
        }

        if (refCount == 0xFFFFFFFF)
        {
            throw new EseCorruptException("LVROOT ulReference = 0xFFFFFFFF (partially deleted LV)");
        }

        if (refCount == 0)
        {
            throw new EseCorruptException("LVROOT ulReference = 0 (unreferenced LV, not returned)");
        }

        return size;
    }

    /// <summary>
    /// Validates the LV chunk the cursor is on (it must belong to <paramref name="lidKey"/> and start at
    /// <paramref name="off"/>) and returns the size of its plain bytes: min(chunk size, bytes left).
    /// </summary>
    internal static int CheckLvChunk(BTreeCursor cursor, ReadOnlySpan<byte> lidKey, long off, uint size, uint chunkSize)
    {
        ReadOnlySpan<byte> ck = cursor.Key;
        if (ck.Length != lidKey.Length + 4 || !ck.StartsWith(lidKey))
        {
            throw new EseCorruptException("LV chunk key does not belong to the LID being read");
        }

        uint chunkOffset = BinaryPrimitives.ReadUInt32BigEndian(ck[lidKey.Length..]);
        if (chunkOffset != off)
        {
            throw new EseCorruptException($"LV chunk offset {chunkOffset} != expected {off}");
        }

        return (int)Math.Min(chunkSize, size - off);
    }

    /// <summary>
    /// Writes the plain bytes of the LV chunk the cursor is on to <paramref name="destination"/>, whose length is the size
    /// <see cref="CheckLvChunk"/> returned: stored as is, or decompressed when the node is shorter than that (longvalue.md 4.3).
    /// </summary>
    internal static void ReadLvChunk(BTreeCursor cursor, Span<byte> destination)
    {
        ReadOnlySpan<byte> data = cursor.Data;
        int expected = destination.Length;
        if (data.Length == expected)
        {
            data.CopyTo(destination);
            return;
        }

        if (data.Length > expected)
        {
            throw new EseCorruptException($"LV chunk of {data.Length} bytes exceeds expected {expected}");
        }

        int plain = EseCompression.GetDecompressedSize(data);
        if (plain != expected)
        {
            // Decoded for its own errors first, as before the size was known up front: a damaged stream is reported as such.
            EseCompression.Decompress(data);
            throw new EseCorruptException($"LV chunk decompressed to {plain} bytes, expected {expected}");
        }

        EseCompression.Decompress(data, destination);
    }

    /// <summary><see cref="ReadLongValue"/> for callers outside a row read: unexpected exceptions become <see cref="EseCorruptException"/>.</summary>
    internal byte[] ReadLongValueGuarded(TableDef table, byte[] lidKey)
    {
        try
        {
            return ReadLongValue(table, lidKey);
        }
        catch (Exception ex) when (EseGuard.IsBackstop(ex))
        {
            throw EseGuard.Convert(Diagnostics, ex);
        }
    }

    /// <summary>
    /// Retrieves a separated long value completely (longvalue.md 4.4): the root, then the chunks in offset order. The
    /// declared size is never trusted for allocation: the output buffer grows (doubling) only as chunks are actually found,
    /// and the chunk loop is bounded by the declared size, which must fit a .NET array.
    /// </summary>
    /// <param name="table">Owning table (its LV tree and LVChunkMax are used).</param>
    /// <param name="lidKey">Big-endian LID bytes (4 for LID32, 8 for LID64, longvalue.md 2.2).</param>
    internal byte[] ReadLongValue(TableDef table, byte[] lidKey)
    {
        uint size = OpenLvRoot(table, lidKey, out uint chunkSize, out BTreeCursor cursor);
        if (size > (uint)Array.MaxLength)
        {
            throw new EseUnsupportedException($"long value of {size} bytes exceeds the maximum array length");
        }

        byte[] output = new byte[Math.Min(size, 4096u)];
        long written = 0;
        for (long off = 0; off < size; off += chunkSize)
        {
            if (!cursor.MoveNext())
            {
                throw new EseCorruptException($"LV ends after {written} of {size} bytes: missing chunk at offset {off}");
            }

            int expected = CheckLvChunk(cursor, lidKey, off, size, chunkSize);
            if (off + expected > output.Length)
            {
                long newLen = Math.Max(off + expected, Math.Min((long)output.Length * 2, size));
                Array.Resize(ref output, (int)newLen);
            }

            ReadLvChunk(cursor, output.AsSpan((int)off, expected));
            written += expected;
        }

        if (output.Length != size)
        {
            Array.Resize(ref output, (int)size);
        }

        EseLog.LongValueRead(Logger);
        return output;
    }

    /// <summary>
    /// LV chunk size C: catalog LVChunkMax when positive, otherwise the page-size formula (longvalue.md 4.2). A negative or
    /// larger-than-page value is rejected.
    /// </summary>
    internal uint ChunkSize(TableDef table)
    {
        if (table.LvChunkMax < 0 || table.LvChunkMax > CbPage)
        {
            throw new EseCorruptException($"table {table.Name}: LVChunkMax {table.LvChunkMax} is outside 0..{CbPage}");
        }

        if (table.LvChunkMax != 0)
        {
            return (uint)table.LvChunkMax;
        }

        return CbPage switch
        {
            <= 8192 => (uint)(CbPage - 82),
            16384 => 4050,
            _ => 8150,
        };
    }
}