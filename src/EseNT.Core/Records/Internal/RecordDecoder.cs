using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using EseNT.Core.Schema;
using EseNT.Core.Values;

namespace EseNT.Core.Records.Internal;

/// <summary>
/// Decodes a data record (leaf node data of a primary index) into column values.
/// Spec: record.md 2.1 (RECHDR), 2.2 (fixed area and null bitmap), 2.3-2.4 (variable offsets and data), 2.5-2.7 (TAGFLD
/// and header byte), 2.9 (MULTIVALUES), 2.8 (TWOVALUES), 2.10 (LID), 3.1 (coltyp sizes and encodings), 4.1-4.6 (algorithms),
/// 4.7 (text decoding), plus catalog.md 2.4 (DefaultValue) for absent columns.
/// Values: null, bool, byte, short, ushort, int, uint, long, ulong, float, double, <see cref="EseDateTime"/>, Guid, string
/// (exact), <see cref="EseRawText"/> (text that is not exactly representable), byte[], object?[] (multi-valued).
/// Every size read from the record is validated before use; failures are <see cref="EseCorruptException"/>.
/// </summary>
internal static class RecordDecoder
{
    private static readonly Encoding? Windows1252 = CodePagesEncodingProvider.Instance.GetEncoding(1252);

    /// <summary>maskFlags of TAGFLD_HEADER (tagfld.hxx:53): the defined header bits; any other bit is unknown.</summary>
    private const byte TaggedValueMask = 0x7F;

    private readonly record struct TaggedEntry(uint Fid, int Start, int End, bool HasHeader, bool NullSmall, bool Derived);

    /// <summary>Decodes the columns of <paramref name="table"/> from <paramref name="rec"/> (all, or those selected by <paramref name="wanted"/>).</summary>
    /// <returns>Values in the order of table.Columns (unselected columns are null).</returns>
    public static object?[] Decode(EseDatabase db, TableDef table, ReadOnlySpan<byte> rec, Func<ColumnDef, bool>? wanted = null) =>
        Decode(db, table, rec, wanted is null ? null : [.. table.Columns.Select(wanted)], deferLongValues: false);

    /// <summary>
    /// Decodes the columns whose flag in <paramref name="wanted"/> is set (all when null). With
    /// <paramref name="deferLongValues"/> a separated long value is returned as an <see cref="EseLongValue"/> handle
    /// instead of being read.
    /// </summary>
    /// <returns>Values in the order of table.Columns (unselected columns are null).</returns>
    public static object?[] Decode(EseDatabase db, TableDef table, ReadOnlySpan<byte> rec, bool[]? wanted, bool deferLongValues)
    {
        if (table.IsEse97Derived)
        {
            throw new EseUnsupportedException(
                $"table {table.Name} is derived from an ESE97-format template: its records carry no fDerived bit on template tagged columns " +
                "(tagfld.hxx:284-289) and this reader does not implement that rule");
        }

        if (rec.Length < 4)
        {
            throw new EseCorruptException($"record of table {table.Name} is {rec.Length} bytes (< 4)");
        }

        bool small = db.CbPage <= 0x2000;
        var header = new RecordHeader(rec);
        int fidFixed = header.FidFixedLastInRec;
        int fidVar = header.FidVarLastInRec;
        int ibEnd = header.IbEndOfFixedData;
        if (fidFixed > 127)
        {
            throw new EseCorruptException($"record of table {table.Name}: last fixed fid {fidFixed} > 127");
        }

        int nVar = fidVar >= 128 ? fidVar - 127 : 0;
        int bitmapStart = ibEnd - ((fidFixed + 7) / 8);
        int varBase = ibEnd + (2 * nVar);
        if (bitmapStart < 4 || varBase > rec.Length || ibEnd > rec.Length)
        {
            throw new EseCorruptException($"record of table {table.Name}: bad header (ibEnd {ibEnd}, length {rec.Length})");
        }

        int tagBase = nVar > 0
            ? varBase + (BinaryPrimitives.ReadUInt16LittleEndian(rec[(ibEnd + (2 * (nVar - 1)))..]) & 0x7FFF)
            : ibEnd;
        if (tagBase > rec.Length)
        {
            throw new EseCorruptException($"record of table {table.Name}: tagged area beyond record");
        }

        var tags = ParseTags(rec, tagBase, small, table.Name);

        var values = new object?[table.Columns.Count];
        for (int i = 0; i < table.Columns.Count; i++)
        {
            var c = table.Columns[i];
            if (wanted is not null && !wanted[i])
            {
                continue;
            }

            if (c.IsFixed)
            {
                values[i] = DecodeFixed(table, c, rec, fidFixed, bitmapStart);
            }
            else if (c.IsVariable)
            {
                values[i] = DecodeVariable(table, c, rec, fidVar, ibEnd, varBase);
            }
            else
            {
                values[i] = DecodeTagged(db, table, c, rec, tags, small, deferLongValues);
            }
        }

        return values;
    }

    private static object? DecodeFixed(TableDef table, ColumnDef c, ReadOnlySpan<byte> rec, int fidFixed, int bitmapStart)
    {
        if (c.Fid > fidFixed)
        {
            return Absent(table, c);
        }

        int ifid = (int)c.Fid - 1;
        byte bm = rec[bitmapStart + (ifid / 8)];
        if ((bm & (1 << (ifid % 8))) != 0)
        {
            return NullOf(c);
        }

        int size = FixedSize(c);
        if (c.FixedOffset < 4 || size <= 0 || (long)c.FixedOffset + size > bitmapStart)
        {
            throw new EseCorruptException($"table {table.Name} column {c.Name}: fixed bytes (offset {c.FixedOffset}, size {size}) outside the fixed area of the record");
        }

        return Scalar(table, c, rec.Slice(c.FixedOffset, size));
    }

    private static object? DecodeVariable(TableDef table, ColumnDef c, ReadOnlySpan<byte> rec, int fidVar, int ibEnd, int varBase)
    {
        if (c.Fid > fidVar)
        {
            return Absent(table, c);
        }

        int k = (int)c.Fid - 128;
        int raw = BinaryPrimitives.ReadUInt16LittleEndian(rec[(ibEnd + (2 * k))..]);
        if ((raw & 0x8000) != 0)
        {
            return NullOf(c);
        }

        int start = k == 0 ? 0 : BinaryPrimitives.ReadUInt16LittleEndian(rec[(ibEnd + (2 * (k - 1)))..]) & 0x7FFF;
        int end = raw & 0x7FFF;
        if (end < start || varBase + end > rec.Length)
        {
            throw new EseCorruptException($"table {table.Name} column {c.Name}: variable bytes outside record");
        }

        return Scalar(table, c, rec.Slice(varBase + start, end - start));
    }

    private static Dictionary<(uint Fid, bool Derived), TaggedEntry> ParseTags(ReadOnlySpan<byte> rec, int tagBase, bool small, string tableName)
    {
        var result = new Dictionary<(uint Fid, bool Derived), TaggedEntry>();
        if (tagBase == rec.Length)
        {
            return result; // no tagged area
        }

        if (tagBase + 4 > rec.Length)
        {
            throw new EseCorruptException($"record of table {tableName}: {rec.Length - tagBase} trailing bytes cannot hold a TAGFLD");
        }

        int count = new TagField(rec.Slice(tagBase, TagField.Size), small).Ib / TagField.Size;
        if (count == 0)
        {
            return result;
        }

        if ((long)tagBase + (4L * count) > rec.Length)
        {
            throw new EseCorruptException($"record of table {tableName}: TAGFLD array beyond record");
        }

        for (int i = 0; i < count; i++)
        {
            var tagfld = new TagField(rec.Slice(tagBase + (TagField.Size * i), TagField.Size), small);
            uint fid = tagfld.Fid;
            int start = tagBase + tagfld.Ib;
            int end = i + 1 < count
                ? tagBase + new TagField(rec.Slice(tagBase + (TagField.Size * (i + 1)), TagField.Size), small).Ib
                : rec.Length;
            if (start < tagBase + (4 * count) || start > end || end > rec.Length)
            {
                throw new EseCorruptException($"record of table {tableName}: TAGFLD {i} value span invalid");
            }

            TagfldFlags tagFlags = tagfld.Flags;
            bool derived = tagFlags.HasFlag(TagfldFlags.Derived);
            bool hasHeader = !small || tagFlags.HasFlag(TagfldFlags.ExtendedInfo);
            bool nullSmall = small && tagFlags.HasFlag(TagfldFlags.NullSmallPage);

            // Template columns of a derived table carry fDerived (0x8000); own columns with the same fid do not (record.md 4.8).
            if (!result.TryAdd((fid, derived), new TaggedEntry(fid, start, end, hasHeader, nullSmall, derived)))
            {
                throw new EseCorruptException($"record of table {tableName}: duplicate TAGFLD for fid {fid} (fDerived {derived})");
            }
        }

        return result;
    }

    private static object? DecodeTagged(EseDatabase db, TableDef table, ColumnDef c, ReadOnlySpan<byte> rec, Dictionary<(uint Fid, bool Derived), TaggedEntry> tags, bool small, bool defer)
    {
        if (!tags.TryGetValue((c.Fid, c.InheritedFromTemplate), out var e))
        {
            return Absent(table, c);
        }

        if (e.NullSmall)
        {
            return NullOf(c);
        }

        var v = rec[e.Start..e.End];
        if (!e.HasHeader)
        {
            return c.FieldFlags.HasFlag(FieldFlags.Multivalued) ? new object?[] { Scalar(table, c, v) } : Scalar(table, c, v);
        }

        if (v.Length < 1)
        {
            throw new EseCorruptException($"table {table.Name} column {c.Name}: tagged value has no header byte");
        }

        var h = (TaggedValueFlags)v[0];
        var body = v[1..];
        if (!small && h.HasFlag(TaggedValueFlags.Null))
        {
            return NullOf(c);
        }

        if (((byte)h & ~TaggedValueMask) != 0)
        {
            throw new EseCorruptException($"table {table.Name} column {c.Name}: unknown header bit 0x80");
        }

        if (h.HasFlag(TaggedValueFlags.Encrypted))
        {
            throw new EseUnsupportedException($"table {table.Name} column {c.Name}: encrypted value (0x40); refused");
        }

        // record.md 2.8: test TWOVALUES (0x10) BEFORE MULTIVALUES (0x08); a header with both bits is TWOVALUES.
        if (h.HasFlag(TaggedValueFlags.TwoValues))
        {
            return TwoValues(table, c, body);
        }

        if (h.HasFlag(TaggedValueFlags.MultiValues))
        {
            return MultiValues(db, table, c, body, h, defer);
        }

        object? single;
        if (h.HasFlag(TaggedValueFlags.Separated))
        {
            single = Separated(db, table, c, body, defer);
        }
        else if (h.HasFlag(TaggedValueFlags.Compressed))
        {
            single = CompressedScalar(table, c, body);
        }
        else
        {
            single = Scalar(table, c, body);
        }

        return c.FieldFlags.HasFlag(FieldFlags.Multivalued) ? new object?[] { single } : single;
    }

    private static object?[] MultiValues(EseDatabase db, TableDef table, ColumnDef c, ReadOnlySpan<byte> body, TaggedValueFlags h, bool defer)
    {
        if (body.Length < 2)
        {
            throw new EseCorruptException($"table {table.Name} column {c.Name}: MULTIVALUES body too short");
        }

        int count = (BinaryPrimitives.ReadUInt16LittleEndian(body) & 0x7FFF) / 2;
        if (count * 2 > body.Length)
        {
            throw new EseCorruptException($"table {table.Name} column {c.Name}: MULTIVALUES offset array beyond body");
        }

        var list = new object?[count];
        for (int k = 0; k < count; k++)
        {
            int raw = BinaryPrimitives.ReadUInt16LittleEndian(body[(2 * k)..]);
            var mvFlags = (MultiValueFlags)raw;
            int start = raw & 0x7FFF;
            int end = k + 1 < count
                ? BinaryPrimitives.ReadUInt16LittleEndian(body[(2 * (k + 1))..]) & 0x7FFF
                : body.Length;
            if (start < 2 * count || end < start || end > body.Length)
            {
                throw new EseCorruptException($"table {table.Name} column {c.Name}: MULTIVALUES instance {k} span invalid");
            }

            var inst = body[start..end];
            if (mvFlags.HasFlag(MultiValueFlags.SeparatedInstance))
            {
                list[k] = Separated(db, table, c, inst, defer);
            }
            else if (k == 0 && h.HasFlag(TaggedValueFlags.Compressed))
            {
                list[k] = CompressedScalar(table, c, inst);
            }
            else
            {
                list[k] = Scalar(table, c, inst);
            }
        }

        return list;
    }

    private static object?[] TwoValues(TableDef table, ColumnDef c, ReadOnlySpan<byte> body)
    {
        if (body.Length < 1 || 1 + body[0] > body.Length)
        {
            throw new EseCorruptException($"table {table.Name} column {c.Name}: TWOVALUES length invalid");
        }

        int cb1 = body[0];
        return new object?[]
        {
            Scalar(table, c, body.Slice(1, cb1)),
            Scalar(table, c, body[(1 + cb1)..]),
        };
    }

    /// <summary>A separated value body is a LID: 4 bytes (LID32) or 8 bytes (LID64), little-endian (record.md 2.10).</summary>
    private static object? Separated(EseDatabase db, TableDef table, ColumnDef c, ReadOnlySpan<byte> body, bool defer)
    {
        byte[] keyBytes;
        if (body.Length == 4)
        {
            keyBytes = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(keyBytes, BinaryPrimitives.ReadUInt32LittleEndian(body));
        }
        else if (body.Length == 8)
        {
            keyBytes = new byte[8];
            BinaryPrimitives.WriteUInt64BigEndian(keyBytes, BinaryPrimitives.ReadUInt64LittleEndian(body));
        }
        else
        {
            throw new EseCorruptException($"table {table.Name} column {c.Name}: LID body length {body.Length}");
        }

        if (defer)
        {
            return new EseLongValue(db, table, c, keyBytes);
        }

        var bytes = db.ReadLongValue(table, keyBytes);
        return Scalar(table, c, bytes);
    }

    /// <summary>
    /// Column absent from the record: its default if the catalog has one, else NULL. A multi-valued column yields a
    /// one-element array for a default (the engine returns the default as value 1, measured on review\Gen2 values_p4096) and an
    /// empty array otherwise.
    /// </summary>
    private static object? Absent(TableDef table, ColumnDef c)
    {
        if (c.HasDefault)
        {
            var v = Scalar(table, c, c.DefaultValue!);
            return c.FieldFlags.HasFlag(FieldFlags.Multivalued) ? new object?[] { v } : v;
        }

        return c.FieldFlags.HasFlag(FieldFlags.Multivalued) ? Array.Empty<object?>() : null;
    }

    private static object?[]? NullOf(ColumnDef c) => c.FieldFlags.HasFlag(FieldFlags.Multivalued) ? Array.Empty<object?>() : null;

    /// <summary>Fixed-column size in bytes per coltyp (record.md 3.1).</summary>
    public static int FixedSize(ColumnDef c) => c.Coltyp switch
    {
        JetColtyp.Bit or JetColtyp.UnsignedByte => 1,
        JetColtyp.Short or JetColtyp.UnsignedShort => 2,
        JetColtyp.Long or JetColtyp.UnsignedLong or JetColtyp.IEEESingle => 4,
        JetColtyp.Currency or JetColtyp.IEEEDouble or JetColtyp.DateTime or JetColtyp.LongLong or JetColtyp.UnsignedLongLong => 8,
        JetColtyp.Guid => 16,
        JetColtyp.Binary or JetColtyp.Text => c.CbMax is >= 1 and <= 255
            ? (int)c.CbMax
            : throw new EseCorruptException($"fixed column {c.Name}: cbMax {unchecked((int)c.CbMax)} is not 1..255"),
        _ => throw new EseUnsupportedException($"fixed column {c.Name} has coltyp {unchecked((int)c.Coltyp)} with no fixed size"),
    };

    private static int Need(TableDef table, ColumnDef c, ReadOnlySpan<byte> b, int size)
    {
        if (b.Length != size)
        {
            throw new EseCorruptException($"table {table.Name} column {c.Name}: {unchecked((int)c.Coltyp)} value has {b.Length} bytes, expected {size}");
        }

        return size;
    }

    /// <summary>Converts raw column bytes (no header) to a typed value (record.md 3.1, 4.7). The length is validated against the type.</summary>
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