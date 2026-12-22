using System.Text;
using Microsoft.Isam.Esent.Interop;

namespace EseNT.SampleGenerator.Databases;

/// <summary>Small databases about one thing each: values that text forms lose, tables without a primary index, deleted columns.</summary>
internal static class ValueDatabases
{
    private static readonly double[] Doubles =
    [
        40000.123456789, 0, BitConverter.UInt64BitsToDouble(1UL << 63), 1.0e300, -1.0e300, 3.0e6, -7.0e5, BitConverter.UInt64BitsToDouble(0x7FF8000000000000),
        double.PositiveInfinity, double.NegativeInfinity, double.Epsilon, 2958465.9999999, 2958466.0, -657434.5, -693593.5, 1.0 / 3.0, 36526.99999999999, -1.25, 0.5,
        43000.00000001157,
    ];

    /// <summary>UTF-16 values, among them lone surrogates in several places, a NUL and noncharacters.</summary>
    private static readonly byte[][] Texts =
    [
        Encoding.Unicode.GetBytes("plain"), [0x00, 0xD8, 0x41, 0x00, 0x42, 0x00], [0x00, 0xDC, 0x41, 0x00], [0x00, 0xDC, 0x00, 0xD8], [0x3D, 0xD8, 0x00, 0xDE],
        [0x41, 0x00, 0x00, 0x00, 0x42, 0x00], [0x00, 0xD8], [0xFF, 0xFF, 0xFE, 0xFF],
    ];

    public static void Values(BuildContext context)
    {
        Engine engine = context.Start();
        EseTable table = EseTable.Create(engine.Session, engine.CreateDatabase(), "Vals", 1)
            .PrimaryId()
            .Column("Dt", JET_coltyp.DateTime, EseTable.Fixed)
            .Column("Dbl", JET_coltyp.IEEEDouble, EseTable.Fixed)
            .Column("Flt", JET_coltyp.IEEESingle, EseTable.Fixed)
            .Column("DtTagged", JET_coltyp.DateTime, EseTable.Tagged)
            .Unicode("TxtU", EseTable.Variable)
            .Column("TxtA", JET_coltyp.Text, EseTable.Variable, codePage: JET_CP.ASCII)
            .Unicode("LTxtU", EseTable.Tagged, type: JET_coltyp.LongText)
            .Column("LTxtA", JET_coltyp.LongText, EseTable.Tagged, codePage: JET_CP.ASCII)
            .Column("MvDef", JET_coltyp.Long, EseTable.MultiValued, defaultValue: BitConverter.GetBytes(77))
            .Column("MvPlain", JET_coltyp.Long, EseTable.MultiValued)
            .PrimaryIndex("+Id");
        byte[] upperHalf = [.. Enumerable.Range(0x80, 0x80).Select(b => (byte)b)];
        byte[] longText = Encoding.Unicode.GetBytes(new string('q', 3000));
        (longText[^2], longText[^1]) = (0x00, 0xD8);   // the last unit of a long value is a lone surrogate
        engine.Session.InBatches(Enumerable.Range(0, Doubles.Length), 1, i => table.Insert(() =>
        {
            byte[] number = BitConverter.GetBytes(Doubles[i]);
            table.Set("Id", i + 1);
            Array.ForEach(["Dt", "Dbl", "DtTagged"], column => table.Set(column, number));
            table.Set("Flt", BitConverter.GetBytes(i switch { 2 => -0.0f, 7 => BitConverter.Int32BitsToSingle(0x7FC00001), _ => (float)(i * 1.1) }));
            table.Set("TxtU", Texts[i % Texts.Length]);
            table.Set("TxtA", i switch { 0 => Encoding.ASCII.GetBytes("ascii"), 1 => upperHalf, _ => [0x81, 0x8D, 0x8F, 0x90, 0x9D, (byte)(0x41 + i)] });
            table.Set("LTxtU", i % 4 == 1 ? longText : Texts[(i + 1) % Texts.Length]);
            if (i % 3 == 0)
            {
                table.Set("LTxtA", [0x81, 0x41, 0xFF]);
            }

            if (i % 2 == 0)
            {
                table.Append("MvPlain", i);
            }

            if (i % 5 == 0)
            {
                table.Append("MvDef", i + 500);
            }
        }));
        engine.Stop();
    }

    public static void NoPrimaryIndex(BuildContext context)
    {
        Engine engine = context.Start();
        JET_SESID session = engine.Session;
        JET_DBID database = engine.CreateDatabase();
        EseTable table = EseTable.Create(session, database, "NoPk", 1)
            .Column("A", JET_coltyp.Long, EseTable.Fixed)
            .Unicode("S", EseTable.Variable)
            .Unicode("L", EseTable.Tagged, type: JET_coltyp.LongText)
            .Column("M", JET_coltyp.Long, EseTable.MultiValued);
        session.InBatches(Enumerable.Range(1, 8), 1, i => table.Insert(() =>
        {
            table.Set("A", i * 11);
            table.Set("S", $"row{i}");
            if (i % 2 == 0)
            {
                table.Set("L", new string((char)('a' + i), 6000));
            }

            table.Append("M", i);
            if (i % 3 == 0)
            {
                table.Append("M", -i);
            }
        }));

        EseTable big = EseTable.Create(session, database, "NoPkBig", 1).Column("A", JET_coltyp.Long, EseTable.Fixed).Unicode("S", EseTable.Variable);
        session.InBatches(Enumerable.Range(1, 3000), 300, i => big.Insert(() =>
        {
            big.Set("A", i);
            big.Set("S", $"big row {i}{new string('.', i % 40)}");
        }));
        session.Transaction(() =>
        {
            Api.JetMove(session, big.Id, JET_Move.First, MoveGrbit.None);
            int row = 0;
            do
            {
                if (++row % 7 == 0)
                {
                    big.Delete();
                }
            }
            while (Api.TryMoveNext(session, big.Id));
        });

        EseTable indexed = EseTable.Create(session, database, "NoPkIdx", 1).Column("A", JET_coltyp.Long, EseTable.Fixed).Unicode("Z", EseTable.Variable).Index("ixA", "-A");
        session.InBatches([50, 10, 30, 20, 40], 1, i => indexed.Insert(() =>
        {
            indexed.Set("A", i);
            indexed.Set("Z", $"z{i}");
        }));
        engine.Stop();
    }

    /// <summary>Tables whose first, middle or last column of a kind was deleted, with rows from before and after.</summary>
    public static void DeletedColumns(BuildContext context)
    {
        Engine engine = context.Start();
        JET_SESID session = engine.Session;
        JET_DBID database = engine.CreateDatabase();
        FillAndDelete("EvF", ["B"], t => t.PrimaryId().Column("A", JET_coltyp.Long, EseTable.Fixed).Column("B", JET_coltyp.Long, EseTable.Fixed)
            .Column("C", JET_coltyp.Long, EseTable.Fixed).Unicode("Name", EseTable.Variable), 6, (t, i) =>
        {
            FillFixed(t, i);
            t.Set("B", 200 + i);
        });
        FillAndDelete("EvFLast", ["B"], t => t.PrimaryId().Column("A", JET_coltyp.Long, EseTable.Fixed).Column("B", JET_coltyp.Long, EseTable.Fixed), 4, (t, i) =>
        {
            t.Set("Id", i);
            t.Set("A", 10 + i);
            t.Set("B", 20 + i);
        });
        foreach ((string name, string[] deleted) in new[] { ("EvV", new[] { "V1", "V3" }), ("EvVLast", ["V3"]) })
        {
            FillAndDelete(name, deleted, t => t.PrimaryId().Unicode("V1", EseTable.Variable).Unicode("V2", EseTable.Variable).Column("V3", JET_coltyp.Binary, EseTable.Variable), 4, (t, i) =>
            {
                t.Set("Id", i);
                t.Set("V1", $"one{i}");
                t.Set("V2", $"two{i}");
                t.Set("V3", [(byte)i, 9, 9]);
            });
        }

        FillAndDelete("EvT", ["T1", "T2", "T3"], t => t.PrimaryId().Column("T1", JET_coltyp.Long, EseTable.Tagged).Unicode("T2", EseTable.Tagged, type: JET_coltyp.LongText)
            .Column("T3", JET_coltyp.Long, EseTable.MultiValued).Column("T4", JET_coltyp.Long, EseTable.Tagged), 4, (t, i) =>
        {
            t.Set("Id", i);
            t.Set("T1", 1000 + i);
            t.Set("T2", $"{new string('x', 5000)}{i}");
            Array.ForEach([7, 8, 9], value => t.Append("T3", value));
            t.Set("T4", 4000 + i);
        });

        EseTable later = EseTable.Open(session, database, "EvF");
        session.InBatches(Enumerable.Range(7, 3), 1, i => later.Insert(() => FillFixed(later, i)));
        EseTable tagged = EseTable.Open(session, database, "EvT");
        session.InBatches(Enumerable.Range(5, 2), 1, i => tagged.Insert(() =>
        {
            tagged.Set("Id", i);
            tagged.Set("T4", 4000 + i);
        }));
        engine.Stop();

        static void FillFixed(EseTable t, int i)
        {
            t.Set("Id", i);
            t.Set("A", 100 + i);
            t.Set("C", 300 + i);
            t.Set("Name", $"n{i}");
        }

        void FillAndDelete(string name, string[] columns, Action<EseTable> create, int rows, Action<EseTable, int> fill)
        {
            EseTable table = EseTable.Create(session, database, name, 1);
            create(table);
            table.PrimaryIndex("+Id");
            session.InBatches(Enumerable.Range(1, rows), 1, i => table.Insert(() => fill(table, i)));
            table.Close();
            table = EseTable.Open(session, database, name, OpenTableGrbit.DenyRead);
            session.Transaction(() => Array.ForEach(columns, column => Api.JetDeleteColumn(session, table.Id, column)));
            table.Close();
        }
    }

    /// <summary>The same, opened once more for writing: the engine then removes the catalog entries of deleted tagged columns.</summary>
    public static void PurgedColumns(BuildContext context)
    {
        DeletedColumns(context);
        Engine engine = context.Start();
        JET_DBID database = engine.AttachDatabase();
        foreach (string name in Api.GetTableNames(engine.Session, database).Where(n => !n.StartsWith("MSys", StringComparison.Ordinal)).ToList())
        {
            EseTable.Open(engine.Session, database, name).Close();
        }

        engine.Stop();
    }
}
