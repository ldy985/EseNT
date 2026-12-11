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
}
