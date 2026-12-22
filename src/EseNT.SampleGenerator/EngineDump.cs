using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.Isam.Esent.Interop;
using Microsoft.Isam.Esent.Interop.Server2003;
using Microsoft.Isam.Esent.Interop.Vista;

namespace EseNT.SampleGenerator;

/// <summary>
/// Writes what esent.dll reads from a database: the tables with their columns, indexes and rows. This is the expected.json
/// the reader's own dump is compared with. Values that JSON would lose are objects: dates and special numbers as
/// <c>{bits}</c>, ill-formed UTF-16 as <c>{utf16le}</c>, text that its code page cannot hold as <c>{cp, hex}</c>.
/// </summary>
internal sealed class EngineDump(JET_SESID session, JET_DBID database, Utf8JsonWriter writer)
{
    private const int UnicodeCodePage = 1200;
    private const int WesternCodePage = 1252;

    private static readonly Encoding Western = CodePagesEncodingProvider.Instance.GetEncoding(WesternCodePage)!;
    private static readonly Encoding StrictUnicode = new UnicodeEncoding(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true);

    /// <summary>Attaches the database read-only and writes its dump. The engine keeps its own files in a temporary folder.</summary>
    public static void Write(string databasePath, int pageSize, string jsonPath)
    {
        string scratch = Directory.CreateTempSubdirectory("esent_dump_").FullName;
        try
        {
            Engine engine = Engine.Start(scratch, pageSize, recovery: false);
            Api.JetAttachDatabase(engine.Session, databasePath, AttachDatabaseGrbit.ReadOnly);
            Api.JetOpenDatabase(engine.Session, databasePath, null, out JET_DBID database, OpenDatabaseGrbit.ReadOnly);
            using (FileStream file = File.Create(jsonPath))
            using (var writer = new Utf8JsonWriter(file, new JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();
                writer.WriteNumber("pageSize", pageSize);
                writer.WriteString("state", "clean");
                new EngineDump(engine.Session, database, writer).WriteTables();
                writer.WriteEndObject();
            }

            engine.Stop();
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
        }
    }

    private void WriteTables()
    {
        writer.WriteStartObject("tables");
        foreach (string name in Api.GetTableNames(session, database).Where(n => !n.StartsWith("MSys", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal))
        {
            Api.JetOpenTable(session, database, name, null, 0, OpenTableGrbit.ReadOnly, out JET_TABLEID table);
            Api.JetGetTableInfo(session, table, out JET_OBJECTINFO information, JET_TblInfo.Default);
            if (information.flags.HasFlag(ObjectInfoFlags.TableTemplate))
            {
                Api.JetCloseTable(session, table);   // a template holds columns for other tables and no rows
                continue;
            }

            writer.WriteStartObject(name);
            (string Name, JET_COLUMNID Id, JET_COLUMNDEF Definition)[] columns = Columns(table);
            WriteColumns(columns, TemplateColumns(table));
            WriteIndexes(table);
            WriteRows(table, columns);
            writer.WriteEndObject();
            Api.JetCloseTable(session, table);
        }

        writer.WriteEndObject();
    }

    private (string Name, JET_COLUMNID Id, JET_COLUMNDEF Definition)[] Columns(JET_TABLEID table) =>
    [
        .. Api.GetColumnDictionary(session, table).Select(column =>
        {
            Api.JetGetTableColumnInfo(session, table, column.Value, out JET_COLUMNDEF definition);
            return (column.Key, column.Value, definition);
        }).OrderBy(column => ColumnNumber(ref column.Value)),
    ];

    /// <summary>The names of the columns a table has from its template table; empty for other tables.</summary>
    private HashSet<string> TemplateColumns(JET_TABLEID table)
    {
        Api.JetGetTableInfo(session, table, out string template, JET_TblInfo.TemplateTableName);
        if (string.IsNullOrEmpty(template))
        {
            return [];
        }

        Api.JetOpenTable(session, database, template, null, 0, OpenTableGrbit.ReadOnly, out JET_TABLEID id);
        HashSet<string> names = [.. Api.GetColumnDictionary(session, id).Keys];
        Api.JetCloseTable(session, id);
        return names;
    }

    private void WriteColumns((string Name, JET_COLUMNID Id, JET_COLUMNDEF Definition)[] columns, HashSet<string> inherited)
    {
        writer.WriteStartArray("columns");
        foreach ((string name, JET_COLUMNID id, JET_COLUMNDEF definition) in columns)
        {
            JET_COLUMNID number = id;
            writer.WriteStartObject();
            writer.WriteString("name", name);
            writer.WriteNumber("columnid", ColumnNumber(ref number));
            writer.WriteNumber("coltyp", (int)definition.coltyp);
            writer.WriteNumber("cbMax", definition.cbMax);
            writer.WriteNumber("grbit", (int)definition.grbit);
            writer.WriteNumber("cp", (int)definition.cp);
            writer.WriteBoolean("inheritedFromTemplate", inherited.Contains(name));
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private void WriteIndexes(JET_TABLEID table)
    {
        writer.WriteStartArray("indexes");
        foreach (IndexInfo index in Api.GetTableIndexes(session, table))
        {
            writer.WriteStartObject();
            writer.WriteString("name", index.Name);
            writer.WriteString("flags", index.Grbit.ToString());
            writer.WriteString("key", string.Concat(index.IndexSegments.Select(s => (s.IsAscending ? "+" : "-") + s.ColumnName)));
            writer.WriteStartArray("segments");
            foreach (IndexSegment segment in index.IndexSegments)
            {
                writer.WriteStartObject();
                writer.WriteString("column", segment.ColumnName);
                writer.WriteBoolean("ascending", segment.IsAscending);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    /// <summary>The rows in the order of the primary index.</summary>
    private void WriteRows(JET_TABLEID table, (string Name, JET_COLUMNID Id, JET_COLUMNDEF Definition)[] columns)
    {
        writer.WriteStartArray("rows");
        for (bool more = Api.TryMoveFirst(session, table); more; more = Api.TryMoveNext(session, table))
        {
            writer.WriteStartObject();
            foreach ((string name, JET_COLUMNID id, JET_COLUMNDEF definition) in columns)
            {
                writer.WritePropertyName(name);
                if (!definition.grbit.HasFlag(ColumndefGrbit.ColumnMultiValued))
                {
                    WriteValue(definition, Api.RetrieveColumn(session, table, id));
                    continue;
                }

                writer.WriteStartArray();
                for (int number = 1; Api.RetrieveColumn(session, table, id, RetrieveColumnGrbit.None, new JET_RETINFO { itagSequence = number }) is { } value; number++)
                {
                    WriteValue(definition, value);
                }

                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private void WriteValue(JET_COLUMNDEF column, byte[]? value)
    {
        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }

        switch (column.coltyp)
        {
            case JET_coltyp.Bit:
                writer.WriteBooleanValue(value[0] != 0);
                break;
            case JET_coltyp.UnsignedByte:
                writer.WriteNumberValue(value[0]);
                break;
            case JET_coltyp.Short:
                writer.WriteNumberValue(BitConverter.ToInt16(value));
                break;
            case JET_coltyp.Long:
                writer.WriteNumberValue(BitConverter.ToInt32(value));
                break;
            case JET_coltyp.Currency or VistaColtyp.LongLong:
                writer.WriteNumberValue(BitConverter.ToInt64(value));
                break;
            case VistaColtyp.UnsignedShort:
                writer.WriteNumberValue(BitConverter.ToUInt16(value));
                break;
            case VistaColtyp.UnsignedLong:
                writer.WriteNumberValue(BitConverter.ToUInt32(value));
                break;
            case EseTable.UnsignedLongLong:
                writer.WriteNumberValue(BitConverter.ToUInt64(value));
                break;
            case JET_coltyp.IEEESingle when BitConverter.ToSingle(value) is var number && float.IsFinite(number) && !(number == 0 && float.IsNegative(number)):
                writer.WriteNumberValue(number);
                break;
            case JET_coltyp.IEEESingle:
                WriteObject("bits", BitConverter.ToUInt32(value).ToString("x8", CultureInfo.InvariantCulture));
                break;
            case JET_coltyp.IEEEDouble when BitConverter.ToDouble(value) is var number && double.IsFinite(number) && !(number == 0 && double.IsNegative(number)):
                writer.WriteNumberValue(number);
                break;
            case JET_coltyp.IEEEDouble or JET_coltyp.DateTime:
                WriteObject("bits", BitConverter.ToUInt64(value).ToString("x16", CultureInfo.InvariantCulture));
                break;
            case JET_coltyp.Binary or JET_coltyp.LongBinary:
                writer.WriteStringValue(Convert.ToHexStringLower(value));
                break;
            case VistaColtyp.GUID:
                writer.WriteStringValue(new Guid(value).ToString());
                break;
            case JET_coltyp.Text or JET_coltyp.LongText when column.cp == JET_CP.ASCII:
                WriteText(value, Western, WesternCodePage);
                break;
            case JET_coltyp.Text or JET_coltyp.LongText:
                WriteText(value, StrictUnicode, UnicodeCodePage);
                break;
            default:
                throw new NotSupportedException($"column type {column.coltyp}");
        }
    }

    private void WriteText(byte[] value, Encoding encoding, int codePage)
    {
        bool odd = codePage == UnicodeCodePage && value.Length % 2 != 0;
        if (!odd && TryDecode(out string text))
        {
            writer.WriteStringValue(text);
        }
        else if (odd || codePage != UnicodeCodePage)
        {
            writer.WriteStartObject();
            writer.WriteNumber("cp", codePage);
            writer.WriteString("hex", Convert.ToHexStringLower(value));
            writer.WriteEndObject();
        }
        else
        {
            WriteObject("utf16le", Convert.ToHexStringLower(value));
        }

        bool TryDecode(out string decoded)
        {
            decoded = "";
            try
            {
                decoded = encoding.GetString(value);
                return encoding.GetBytes(decoded).AsSpan().SequenceEqual(value);
            }
            catch (ArgumentException)
            {
                return false;
            }
        }
    }

    private void WriteObject(string name, string value)
    {
        writer.WriteStartObject();
        writer.WriteString(name, value);
        writer.WriteEndObject();
    }

    /// <summary>The number of a column id; ManagedEsent keeps it internal.</summary>
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "Value")]
    private static extern ref uint ColumnNumber(ref JET_COLUMNID id);
}
