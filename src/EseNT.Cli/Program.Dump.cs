using System.Globalization;
using System.Text;
using System.Text.Json;
using EseNT.Core;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using EseNT.Core.Log;
using EseNT.Core.Pages;
using EseNT.Core.Records;
using EseNT.Core.Redo;
using EseNT.Core.Schema;
using EseNT.Core.Storage;
using EseNT.Core.Values;
using Microsoft.Extensions.Logging;

namespace EseNT.Cli;

internal static partial class Program
{
    /// <summary>Result of one dump: exit code, the state written to the file, replay counters (null when none), error text.</summary>
    internal sealed record DumpResult(int Rc, string State, ReplayStats? Stats, string Error, int Corrections = 0, int Backstops = 0, string ErrorType = "", bool CatalogFromShadow = false);

    internal static int Dump(string edbPath, string outPath, Mode mode)
    {
        var r = DumpCore(edbPath, outPath, mode, verbose: true);
        return r.Rc;
    }

    /// <summary>
    /// --streams: every file is handed to the library as a plain (non-file) stream that returns short reads, through an
    /// <see cref="EseContext"/> built by hand. Proves the library needs no file system access of its own.
    /// </summary>
    internal static bool _useStreams;

    /// <summary>
    /// --lazy: rows are read as the library does by default (deferred long values), and each long value is then pulled
    /// through its stream in odd-sized pieces (after a seek to its tail and back), so a dump made this way must equal the
    /// dump made without the flag, which asks the library to materialize every long value.
    /// </summary>
    internal static bool _lazy;

    internal static readonly EseReadOptions LazyRead = new() { LongValues = EseLongValueMode.Deferred };

    /// <summary>Reads a deferred long value through its stream and decodes it; other values pass through.</summary>
    internal static object? Materialize(object? v)
    {
        switch (v)
        {
            case EseLongValue lv:
            {
                using Stream s = lv.OpenRead();
                if (s.Length != lv.Size)
                {
                    throw new InvalidOperationException("stream length differs from EseLongValue.Size");
                }

                // The declared size is not trusted for allocation (a damaged root can declare 4 GB): the copy grows as bytes arrive.
                byte[] tail = new byte[Math.Min(10, s.Length)];
                s.Seek(-tail.Length, SeekOrigin.End);
                s.ReadExactly(tail);
                s.Position = 0;
                using var collected = new MemoryStream();
                byte[] piece = new byte[777];
                for (int n; (n = s.Read(piece, 0, piece.Length)) > 0;)
                {
                    collected.Write(piece, 0, n);
                }

                byte[] all = collected.ToArray();
                if (all.Length != s.Length || !all.AsSpan(all.Length - tail.Length).SequenceEqual(tail))
                {
                    throw new InvalidOperationException("long value stream: tail read after seek differs from sequential read");
                }

                return lv.Decode(all);
            }

            case object?[] arr:
            {
                var copy = new object?[arr.Length];
                for (int i = 0; i < arr.Length; i++)
                {
                    copy[i] = Materialize(arr[i]);
                }

                return copy;
            }

            default:
                return v;
        }
    }

    internal static void WriteTable(Utf8JsonWriter w, EseDatabase db, TableDef table)
    {
        w.WriteStartObject(table.Name);

        w.WriteStartArray("columns");
        foreach (var c in table.Columns)
        {
            w.WriteStartObject();
            w.WriteString("name", c.Name);
            w.WriteNumber("columnid", c.ColumnId);
            w.WriteNumber("coltyp", unchecked((int)c.Coltyp));
            w.WriteString("coltypName", ColtypName(c.Coltyp));
            w.WriteNumber("cbMax", c.CbMax);
            w.WriteNumber("grbit", (uint)c.Grbit);
            w.WriteString("grbitNames", GrbitNames((uint)c.Grbit));
            w.WriteNumber("cp", (ushort)c.CodePage);
            w.WriteBoolean("inheritedFromTemplate", c.InheritedFromTemplate);
            w.WriteEndObject();
        }

        w.WriteEndArray();

        w.WriteStartArray("indexes");
        foreach (var idx in table.Indexes)
        {
            w.WriteStartObject();
            w.WriteString("name", idx.Name);
            w.WriteString("flags", IndexFlagNames((uint)idx.Grbit));
            w.WriteString("key", KeyString(table, idx));
            w.WriteStartArray("segments");
            foreach (var seg in idx.Segments)
            {
                w.WriteStartObject();
                w.WriteString("column", table.TryGetColumn(seg.ColumnId, out ColumnDef? segColumn) ? segColumn.Name : $"?{seg.ColumnId}");
                w.WriteBoolean("ascending", seg.Ascending);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
        }

        w.WriteEndArray();

        w.WriteStartArray("rows");
        foreach (var row in db.ReadRows(table, _lazy ? LazyRead : EseReadOptions.Materialized))
        {
            w.WriteStartObject();
            for (int i = 0; i < table.Columns.Count; i++)
            {
                w.WritePropertyName(table.Columns[i].Name);
                WriteValue(w, _lazy ? Materialize(row.Values[i]) : row.Values[i]);
            }

            w.WriteEndObject();
        }

        w.WriteEndArray();
        w.WriteEndObject();
    }

    internal static void WriteValue(Utf8JsonWriter w, object? v)
    {
        switch (v)
        {
            case null:
                w.WriteNullValue();
                break;
            case bool b:
                w.WriteBooleanValue(b);
                break;
            case byte by:
                w.WriteNumberValue(by);
                break;
            case short s:
                w.WriteNumberValue(s);
                break;
            case ushort us:
                w.WriteNumberValue(us);
                break;
            case int i:
                w.WriteNumberValue(i);
                break;
            case uint ui:
                w.WriteNumberValue(ui);
                break;
            case long l:
                w.WriteNumberValue(l);
                break;
            case ulong ul:
                w.WriteNumberValue(ul);
                break;
            case float f:
                if (float.IsFinite(f) && !(f == 0 && float.IsNegative(f)))
                {
                    w.WriteNumberValue(f);
                }
                else
                {
                    w.WriteStartObject();
                    w.WriteString("bits", BitConverter.SingleToUInt32Bits(f).ToString("x8", CultureInfo.InvariantCulture));
                    w.WriteEndObject();
                }

                break;
            case double d:
                if (double.IsFinite(d) && !(d == 0 && double.IsNegative(d)))
                {
                    w.WriteNumberValue(d);
                }
                else
                {
                    w.WriteStartObject();
                    w.WriteString("bits", BitConverter.DoubleToUInt64Bits(d).ToString("x16", CultureInfo.InvariantCulture));
                    w.WriteEndObject();
                }

                break;
            case EseDateTime edt:
                // The raw 8-byte double is authoritative ("bits"); "iso" is informational and empty when the value has no DateTime.
                w.WriteStartObject();
                w.WriteString("bits", edt.Bits.ToString("x16", CultureInfo.InvariantCulture));
                w.WriteString("iso", edt.Iso);
                w.WriteEndObject();
                break;
            case EseRawText rt:
                w.WriteStartObject();
                w.WriteNumber("cp", (ushort)rt.CodePage);
                w.WriteString("hex", Convert.ToHexStringLower(rt.Bytes));
                w.WriteEndObject();
                break;
            case Guid g:
                w.WriteStringValue(g.ToString());
                break;
            case string str:
                if (IsWellFormedUtf16(str))
                {
                    w.WriteStringValue(str);
                }
                else
                {
                    // Lone surrogates cannot be written as a JSON string without changing them: write the UTF-16 code units.
                    var raw = new byte[str.Length * 2];
                    for (int k = 0; k < str.Length; k++)
                    {
                        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(k * 2), str[k]);
                    }

                    w.WriteStartObject();
                    w.WriteString("utf16le", Convert.ToHexStringLower(raw));
                    w.WriteEndObject();
                }

                break;
            case byte[] bytes:
                w.WriteStringValue(Convert.ToHexStringLower(bytes));
                break;
            case object?[] list:
                w.WriteStartArray();
                foreach (var item in list)
                {
                    WriteValue(w, item);
                }

                w.WriteEndArray();
                break;
            default:
                throw new InvalidOperationException($"unexpected value type {v.GetType()}");
        }
    }

    internal static bool IsWellFormedUtf16(string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= s.Length || !char.IsLowSurrogate(s[i + 1]))
                {
                    return false;
                }

                i++;
            }
            else if (char.IsLowSurrogate(c))
            {
                return false;
            }
        }

        return true;
    }

    internal static string ColtypName(JetColtyp t) => t switch
    {
        JetColtyp.Bit => "Bit",
        JetColtyp.UnsignedByte => "UnsignedByte",
        JetColtyp.Short => "Short",
        JetColtyp.Long => "Long",
        JetColtyp.Currency => "Currency",
        JetColtyp.IEEESingle => "IEEESingle",
        JetColtyp.IEEEDouble => "IEEEDouble",
        JetColtyp.DateTime => "DateTime",
        JetColtyp.Binary => "Binary",
        JetColtyp.Text => "Text",
        JetColtyp.LongBinary => "LongBinary",
        JetColtyp.LongText => "LongText",
        JetColtyp.Slv => "SLV",
        JetColtyp.UnsignedLong => "UnsignedLong",
        JetColtyp.LongLong => "LongLong",
        JetColtyp.Guid => "GUID",
        JetColtyp.UnsignedShort => "UnsignedShort",
        JetColtyp.UnsignedLongLong => "UnsignedLongLong",
        _ => ((int)t).ToString(CultureInfo.InvariantCulture),
    };

    internal static string GrbitNames(uint g)
    {
        var names = new List<string>();
        void Add(uint bit, string name)
        {
            if ((g & bit) != 0)
            {
                names.Add(name);
            }
        }

        Add(0x1, "ColumnFixed");
        Add(0x2, "ColumnTagged");
        Add(0x4, "ColumnNotNULL");
        Add(0x8, "ColumnVersion");
        Add(0x10, "ColumnAutoincrement");
        Add(0x400, "ColumnMultiValued");
        Add(0x800, "ColumnEscrowUpdate");
        Add(0x4000, "ColumnFinalize");
        Add(0x8000, "ColumnUserDefinedDefault");
        Add(0x20000, "ColumnDeleteOnZero");
        Add(0x80000, "ColumnCompressed");
        Add(0x100000, "ColumnEncrypted");
        return names.Count == 0 ? "None" : string.Join(", ", names);
    }

    internal static string IndexFlagNames(uint g)
    {
        var names = new List<string>();
        void Add(uint bit, string name)
        {
            if ((g & bit) != 0)
            {
                names.Add(name);
            }
        }

        Add(0x1, "IndexUnique");
        Add(0x2, "IndexPrimary");
        Add(0x4, "IndexDisallowNull");
        Add(0x8, "IndexIgnoreNull");
        Add(0x20, "IndexIgnoreAnyNull");
        Add(0x40, "IndexIgnoreFirstNull");
        Add(0x400, "IndexSortNullsHigh");
        Add(0x1000, "IndexTuples");
        Add(0x4000, "IndexCrossProduct");
        Add(0x8000, "IndexKeyMost");
        Add(0x10000, "IndexDisallowTruncation");
        Add(0x20000, "IndexNestedTable");
        Add(0x40000, "IndexDotNetGuid");
        Add(0x100000, "IndexDeferredPopulate");
        uint unnamed = g & ~0x17D46FU;
        if (unnamed != 0)
        {
            names.Add("0x" + unnamed.ToString("X", CultureInfo.InvariantCulture));
        }

        return names.Count == 0 ? "None" : string.Join(", ", names);
    }

    internal static string KeyString(TableDef table, IndexDef idx)
    {
        var sb = new StringBuilder();
        foreach (var seg in idx.Segments)
        {
            sb.Append(seg.Ascending ? '+' : '-');
            sb.Append(table.TryGetColumn(seg.ColumnId, out ColumnDef? segColumn) ? segColumn.Name : "?");
        }

        return sb.ToString();
    }
}