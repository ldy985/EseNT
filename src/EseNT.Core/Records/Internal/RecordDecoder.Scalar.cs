using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using EseNT.Core.Schema;
using EseNT.Core.Values;

namespace EseNT.Core.Records.Internal;

internal static partial class RecordDecoder
{
    private static int Need(TableDef table, ColumnDef c, ReadOnlySpan<byte> b, int size)
    {
        if (b.Length != size)
        {
            throw new EseCorruptException($"table {table.Name} column {c.Name}: {unchecked((int)c.Coltyp)} value has {b.Length} bytes, expected {size}");
        }

        return size;
    }

    /// <summary>Decompresses stored column bytes (compression.md) and converts them with <see cref="Scalar"/>.</summary>
    private static object? CompressedScalar(TableDef table, ColumnDef c, ReadOnlySpan<byte> stored)
    {
        // The plain bytes live only until the value is built from them: on the stack when small, else in a pooled array.
        int size = EseCompression.GetDecompressedSize(stored);
        byte[]? rented = null;
        Span<byte> plain = size <= 512 ? stackalloc byte[512] : (rented = ArrayPool<byte>.Shared.Rent(size));
        try
        {
            EseCompression.Decompress(stored, plain);
            return Scalar(table, c, plain[..size]);
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }

    /// <summary>Converts raw column bytes (no header) to a typed value (record.md 3.1, 4.7). The length is validated against the type.</summary>
    public static object? Scalar(TableDef table, ColumnDef c, ReadOnlySpan<byte> b)
    {
        switch (c.Coltyp)
        {
            case JetColtyp.Bit:
                Need(table, c, b, 1);
                return b[0] != 0;
            case JetColtyp.UnsignedByte:
                Need(table, c, b, 1);
                return b[0];
            case JetColtyp.Short:
                Need(table, c, b, 2);
                return BinaryPrimitives.ReadInt16LittleEndian(b);
            case JetColtyp.UnsignedShort:
                Need(table, c, b, 2);
                return BinaryPrimitives.ReadUInt16LittleEndian(b);
            case JetColtyp.Long:
                Need(table, c, b, 4);
                return BinaryPrimitives.ReadInt32LittleEndian(b);
            case JetColtyp.UnsignedLong:
                Need(table, c, b, 4);
                return BinaryPrimitives.ReadUInt32LittleEndian(b);
            case JetColtyp.Currency:
            case JetColtyp.LongLong:
                Need(table, c, b, 8);
                return BinaryPrimitives.ReadInt64LittleEndian(b);
            case JetColtyp.UnsignedLongLong:
                Need(table, c, b, 8);
                return BinaryPrimitives.ReadUInt64LittleEndian(b);
            case JetColtyp.IEEESingle:
                Need(table, c, b, 4);
                return BinaryPrimitives.ReadSingleLittleEndian(b);
            case JetColtyp.IEEEDouble:
                Need(table, c, b, 8);
                return BinaryPrimitives.ReadDoubleLittleEndian(b);
            case JetColtyp.DateTime:
                Need(table, c, b, 8);
                return new EseDateTime(BinaryPrimitives.ReadUInt64LittleEndian(b));
            case JetColtyp.Guid:
                Need(table, c, b, 16);
                return new Guid(b);
            case JetColtyp.Binary:
            case JetColtyp.LongBinary:
                return b.ToArray();
            case JetColtyp.Text:
            case JetColtyp.LongText:
                return DecodeText(table, c, b);
            default:
                throw new EseUnsupportedException($"table {table.Name} column {c.Name}: coltyp {unchecked((int)c.Coltyp)} not supported");
        }
    }

    /// <summary>
    /// Text decoding without loss. Unicode (1200): the bytes are UTF-16LE code units and are copied as they are, so unpaired
    /// surrogates survive (the engine does not validate UTF-16). 1252 (and 0, which the engine turns into 1252 when the column is
    /// created, fcreate.cxx:909-919) decodes through the Windows-1252 table when that round-trips to the same bytes. Anything else
    /// (the engine accepts no other code page, fcreate.cxx:916) is returned as <see cref="EseRawText"/> with a best-effort string.
    /// </summary>
    private static object DecodeText(TableDef table, ColumnDef c, ReadOnlySpan<byte> b)
    {
        if (c.CodePage == CodePage.Unicode)
        {
            if ((b.Length & 1) != 0)
            {
                // The engine stores text as opaque bytes and does not require an even count (seen in the Windows Update
                // DataStore.edb); returned raw, never truncated.
                return new EseRawText(b.ToArray(), CodePage.Unicode, Encoding.Unicode.GetString(b[..(b.Length - 1)]));
            }

            return string.Create(b.Length / 2, b, static (chars, bytes) =>
            {
                for (int i = 0; i < chars.Length; i++)
                {
                    chars[i] = (char)BinaryPrimitives.ReadUInt16LittleEndian(bytes[(2 * i)..]);
                }
            });
        }

        if ((c.CodePage == CodePage.English || c.CodePage == CodePage.None) && Windows1252 is not null)
        {
            string s = Windows1252.GetString(b);
            if (Windows1252.GetByteCount(s) == b.Length && Windows1252.GetBytes(s).AsSpan().SequenceEqual(b))
            {
                return s;
            }

            return new EseRawText(b.ToArray(), c.CodePage, s);
        }

        Encoding? enc = null;
        try
        {
            enc = c.CodePage > 0 ? CodePagesEncodingProvider.Instance.GetEncoding((int)c.CodePage) : null;
        }
        catch (ArgumentException)
        {
            // invalid code page number: fall through to Latin-1
        }

        string text = enc is not null ? enc.GetString(b) : Encoding.Latin1.GetString(b);
        return new EseRawText(b.ToArray(), c.CodePage, text);
    }
}
