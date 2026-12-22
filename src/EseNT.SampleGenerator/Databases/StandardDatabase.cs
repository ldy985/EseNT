using System.Text;
using Microsoft.Isam.Esent.Interop;
using Microsoft.Isam.Esent.Interop.Vista;

namespace EseNT.SampleGenerator.Databases;

/// <summary>
/// Four tables that cover the common column kinds, value sizes and compression: Simple (every kind), Wide (many columns),
/// Empty and Big (a deep tree). The rows follow from their number, so every page size and format holds the same data.
/// </summary>
internal sealed class StandardDatabase
{
    private const int SimpleRows = 500;
    private const int BigRows = 20000;
    private const int LastBatch = 200;

    /// <summary>Lengths of the compressed columns by row number: three ways to compress, long values, and random data that does not.</summary>
    private static readonly int[] CompressedLengths = [20, 200, 3000, 100000, 5000];

    private readonly JET_SESID _session;

    private StandardDatabase(JET_SESID session, EseTable simple, EseTable wide, EseTable empty, EseTable big)
    {
        _session = session;
        (Simple, Wide, Empty, Big) = (simple, wide, empty, big);
    }

    public EseTable Simple { get; }

    public EseTable Wide { get; }

    public EseTable Empty { get; }

    public EseTable Big { get; }

    /// <summary>Makes the database and shuts it down.</summary>
    public static void Clean(BuildContext context)
    {
        Engine engine = context.Start();
        Create(engine);
        engine.Stop();
    }

    /// <summary>The same database, with the engine killed instead.</summary>
    public static void Dirty(BuildContext context)
    {
        Create(context.Start());
        Engine.Crash();
    }

    /// <summary>Killed with a transaction open, whose log records a second session has flushed.</summary>
    public static void DirtyWithOpenTransaction(BuildContext context)
    {
        Engine engine = context.Start();
        StandardDatabase tables = Create(engine);
        tables.Empty.Close();   // the handle that created the table locks it
        engine.Session.Begin();
        for (int id = BigRows + 1; id <= BigRows + 300; id++)
        {
            tables.InsertBig(id);
        }

        for (int id = 30; id <= 79; id++)
        {
            tables.Simple.Replace(id, () =>
            {
                tables.Simple.Set("Name", $"uncommitted-{id}");
                if (id % 2 == 0)
                {
                    tables.Simple.Set("Note", new string('U', 6000 + id));
                }
            });
        }

        for (int id = 1; id <= 100; id++)
        {
            tables.Big.Delete(id);
        }

        FlushLog(engine);
        Engine.Crash();
    }

    /// <summary>Commits the only row of Empty on a second session.</summary>
    public static void FlushLog(Engine engine) => engine.FlushLogWithRow("Empty", empty =>
    {
        empty.Set("Id", 1);
        empty.Set("Name", "flush");
    });

    /// <summary>Creates the tables and the rows; the last batch of changes is one durable commit.</summary>
    public static StandardDatabase Create(Engine engine)
    {
        JET_SESID session = engine.Session;
        JET_DBID database = engine.CreateDatabase();
        var tables = new StandardDatabase(
            session,
            CreateSimple(EseTable.Create(session, database, "Simple")),
            CreateWide(EseTable.Create(session, database, "Wide")),
            EseTable.Create(session, database, "Empty").PrimaryId().Unicode("Name", EseTable.Variable, 100).PrimaryIndex("+Id"),
            EseTable.Create(session, database, "Big").PrimaryId().Column("Payload", JET_coltyp.Binary, EseTable.Fixed, 200).PrimaryIndex("+Id"));
        tables.Fill();
        return tables;
    }

    /// <summary>The tables of an existing database.</summary>
    public static StandardDatabase Open(JET_SESID session, JET_DBID database) => new(
        session, EseTable.Open(session, database, "Simple"), EseTable.Open(session, database, "Wide"),
        EseTable.Open(session, database, "Empty"), EseTable.Open(session, database, "Big"));

    public void InsertBig(int id) => Big.Insert(() =>
    {
        Big.Set("Id", id);
        Big.Set("Payload", Bytes(200, j => (id * 13) + (j * 5)));
    });

    public void Rename(int id, string name) => Simple.Replace(id, () => Simple.Set("Name", name));

    private static EseTable CreateSimple(EseTable table) => table
        .PrimaryId()
        .Column("Flag", JET_coltyp.Bit, EseTable.Fixed, 1)
        .Column("Small", JET_coltyp.Short, EseTable.Fixed, 2)
        .Column("Big", JET_coltyp.Currency, EseTable.Fixed, 8)
        .Column("Dbl", JET_coltyp.IEEEDouble, EseTable.Fixed, 8)
        .Column("When", JET_coltyp.DateTime, EseTable.Fixed, 8)
        .Column("G", VistaColtyp.GUID, EseTable.Fixed, 16)
        .Column("U8", JET_coltyp.UnsignedByte, EseTable.Fixed, 1)
        .Column("U32", VistaColtyp.UnsignedLong, EseTable.Fixed, 4)
        .Unicode("Name", EseTable.Variable, 200)
        .Column("Ascii", JET_coltyp.Text, EseTable.Variable, 50, JET_CP.ASCII)
        .Column("Bin", JET_coltyp.Binary, EseTable.Variable, 64)
        .Unicode("Note", EseTable.Tagged, type: JET_coltyp.LongText)
        .Column("Blob", JET_coltyp.LongBinary, EseTable.Tagged)
        .Column("Opt", JET_coltyp.Long, EseTable.Tagged, 4)
        .Unicode("Multi", EseTable.MultiValued, type: JET_coltyp.LongText)
        .Unicode("Zip", EseTable.Tagged | EseTable.Compressed, type: JET_coltyp.LongText)
        .Column("ZipBin", JET_coltyp.LongBinary, EseTable.Tagged | EseTable.Compressed)
        .Column("Def", JET_coltyp.Long, EseTable.Fixed, 4, defaultValue: BitConverter.GetBytes(42))
        .PrimaryIndex("+Id")
        .Index("ixName", "+Name")
        .Index("ixSmallBig", "+Small\0-Big");

    private static EseTable CreateWide(EseTable table)
    {
        table.PrimaryId("F00");
        for (int k = 1; k < 40; k++)
        {
            table.Column($"F{k:00}", JET_coltyp.Long, EseTable.Fixed, 4);
        }

        for (int k = 0; k < 30; k++)
        {
            table.Column($"T{k:00}", JET_coltyp.Long, EseTable.Tagged, 4);
        }

        return table.PrimaryIndex("+F00");
    }

    private void Fill()
    {
        _session.InBatches(Enumerable.Range(1, SimpleRows), 25, InsertSimple);
        _session.InBatches(Enumerable.Range(1, 50), 50, InsertWide);
        _session.InBatches(Enumerable.Range(1, BigRows - LastBatch), 500, InsertBig);
        _session.InBatches(Enumerable.Range(401, 100).Where(id => id % 7 == 0), 100, Simple.Delete);
        _session.InBatches(Enumerable.Range(10, 10), 10, id => Rename(id, $"upd-{id}-Ærø"));
        _session.Transaction(() =>
        {
            for (int id = BigRows - LastBatch + 1; id <= BigRows; id++)
            {
                InsertBig(id);
            }

            Rename(25, "final-25-Ærø-名前");
        });
    }

    private void InsertWide(int i) => Wide.Insert(() =>
    {
        Wide.Set("F00", i);
        for (int k = 1; k < 40; k++)
        {
            Wide.Set($"F{k:00}", (i * 100) + k);
        }

        for (int k = 0; k < 30; k++)
        {
            if ((i + k) % 4 == 0)
            {
                Wide.Set($"T{k:00}", (i * 1000) + k);
            }
        }
    });

    // A column is left out of the rows that a prime of its own divides, so that every mix of NULLs occurs.
    private void InsertSimple(int i) => Simple.Insert(() =>
    {
        Simple.Set("Id", i);
        SetUnless(i % 11 == 0, "Flag", () => [i % 2 == 0 ? (byte)0xFF : (byte)0]);
        SetUnless(i % 13 == 0, "Small", () => BitConverter.GetBytes((short)((i * 3) - 700)));
        SetUnless(i % 17 == 0, "Big", () => BitConverter.GetBytes(i * 1234567L));
        SetUnless(i % 19 == 0, "Dbl", () => BitConverter.GetBytes((i * 0.5) + 0.25));
        SetUnless(i % 23 == 0, "When", () => BitConverter.GetBytes(new DateTime(2000, 1, 1).AddHours(i * 7).ToOADate()));
        SetUnless(i % 29 == 0, "G", () => new Guid(i, (short)(i % 1000), 0x10, 1, 2, 3, 4, 5, 6, 7, (byte)(i & 0xFF)).ToByteArray());
        SetUnless(i % 31 == 0, "U8", () => [(byte)(i & 0xFF)]);
        SetUnless(i % 37 == 0, "U32", () => BitConverter.GetBytes((uint)i * 100003));
        SetUnless(i % 41 == 0, "Name", () => Encoding.Unicode.GetBytes(i % 13 == 5 ? "" : $"Ærø-ψ-名前-{i}{new string((char)('a' + (i % 26)), i % 60)}"));
        SetUnless(i % 43 == 0, "Ascii", () => Encoding.Latin1.GetBytes($"ascii-{i}-é-{i % 7}"));
        SetUnless(i % 47 == 0, "Bin", () => Bytes(i % 65, j => i + j));
        SetUnless(i % 5 == 1, "Note", () => Encoding.Unicode.GetBytes(Note(i)));
        SetUnless(i % 8 == 5, "Blob", () => Bytes((i % 4) switch { 0 => 0, 1 => 10, 2 => 2000, _ => 70000 }, j => (i * 31) + (j * 7)));
        SetUnless(i % 3 != 0, "Opt", () => BitConverter.GetBytes(i * 10));
        for (int k = 0; k < (i % 4) switch { 0 => 0, 1 => 1, 2 => 2, _ => 5 }; k++)
        {
            Simple.Append("Multi", Encoding.Unicode.GetBytes($"m{i}-{k}-ü"));
        }

        int length = CompressedLengths[i % 5];
        bool random = i % 5 == 4;
        uint textState = unchecked((uint)i * 2654435761u) + 12345u, binaryState = ((uint)i * 40503u) + 777u;
        SetUnless(i % 12 == 7, "Zip", () => Encoding.Unicode.GetBytes(random
            ? string.Create(length, 0, (text, _) => { foreach (ref char c in text) { c = (char)(0x21 + (XorShift(ref textState) % 94)); } })
            : string.Concat(Enumerable.Repeat($"Zip-{i}-", (length / 6) + 1))[..length]));
        SetUnless(i % 11 == 6, "ZipBin", () => Bytes(length, j => random ? (int)(XorShift(ref binaryState) & 0xFF) : 0x41 + (j % 4)));
        SetUnless(i % 50 != 0, "Def", () => BitConverter.GetBytes(i));
    });

    /// <summary>Every sixth note is longer than 5000 characters, so that it is stored outside the record.</summary>
    private static string Note(int i)
    {
        if (i % 6 != 0)
        {
            return $"note {i}{(i % 3 == 0 ? " ünï" : "")}";
        }

        var text = new StringBuilder($"[{i}]");
        while (text.Length < 5001 + (i % 7))
        {
            text.Append((char)('a' + (text.Length % 26)));
        }

        return text.ToString();
    }

    private void SetUnless(bool skip, string column, Func<byte[]> value)
    {
        if (!skip)
        {
            Simple.Set(column, value());
        }
    }

    private static uint XorShift(ref uint state)
    {
        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;
        return state;
    }

    private static byte[] Bytes(int length, Func<int, int> value) => [.. Enumerable.Range(0, length).Select(j => (byte)(value(j) & 0xFF))];
}
