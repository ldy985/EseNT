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
internal static partial class RecordDecoder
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

        List<ColumnDef> columns = table.ColumnList;
        var values = new object?[columns.Count];
        for (int i = 0; i < columns.Count; i++)
        {
            ColumnDef c = columns[i];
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

    /// <summary>
    /// Column absent from the record: its default if the catalog has one, else NULL. A multi-valued column yields a
    /// one-element array for a default (the engine returns the default as value 1, measured on the sample review_values_p4096) and an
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
}
