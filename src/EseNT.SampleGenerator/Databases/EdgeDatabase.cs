using System.Text;
using Microsoft.Isam.Esent.Interop;
using Microsoft.Isam.Esent.Interop.Vista;

namespace EseNT.SampleGenerator.Databases;

/// <summary>
/// The corners of the record format: records as big as the page allows, multi-valued columns of every kind, defaults and
/// columns added after the rows, template tables, deleted rows, and the smallest and largest value of every type.
/// </summary>
internal static class EdgeDatabase
{
    public static void Clean(BuildContext context)
    {
        Engine engine = context.Start();
        JET_SESID session = engine.Session;
        JET_DBID database = engine.CreateDatabase();
        LargestRecords(session, database);
        TaggedValues(session, database);
        Defaults(session, database);
        Templates(session, database);
        DeletedRows(session, database);
        Types(session, database);
        engine.Stop();
    }

    /// <summary>A pattern of bytes that depends on the row.</summary>
    public static byte[] Pattern(int seed, int length, int step) => [.. Enumerable.Range(0, length).Select(j => (byte)(((seed * 31) + (j * step)) & 0xFF))];

    /// <summary>30 rows with as many of the 120 variable columns set as the engine accepts, at four value sizes.</summary>
    private static void LargestRecords(JET_SESID session, JET_DBID database)
    {
        EseTable table = EseTable.Create(session, database, "WideRec").PrimaryId();
        for (int j = 0; j < 120; j++)
        {
            table.Column($"V{j:000}", JET_coltyp.Binary, EseTable.Variable, 255);
        }

        for (int k = 0; k < 20; k++)
        {
            table.Column($"T{k:00}", JET_coltyp.Long, EseTable.Tagged, 4);
        }

        for (int k = 0; k < 10; k++)
        {
            table.Column($"B{k:00}", JET_coltyp.Binary, EseTable.Tagged, 200);
        }

        table.PrimaryIndex("+Id");
        int[] sizes = [255, 200, 128, 64];
        for (int i = 1; i <= 30; i++)
        {
            session.Transaction(() => InsertLargest(table, 120, count =>
            {
                table.Set("Id", i);
                for (int j = 0; j < count; j++)
                {
                    table.Set($"V{j:000}", Pattern(i + j, sizes[i % 4], 5));
                }

                for (int k = 0; k < 20; k++)
                {
                    if ((i + k) % 3 != 0)
                    {
                        table.Set($"T{k:00}", (i * 100) + k);
                    }
                }

                for (int k = 0; k < 10; k++)
                {
                    if ((i + k) % 2 == 0)
                    {
                        table.Set($"B{k:00}", Pattern((i * 3) + k, 200, 11));
                    }
                }
            }));
        }
    }

    /// <summary>Inserts the row with the largest count of columns that the engine accepts.</summary>
    public static void InsertLargest(EseTable table, int columns, Action<int> fill)
    {
        for (int count = columns; count >= 0; count--)
        {
            if (table.TryInsert(() => fill(count)))
            {
                return;
            }
        }

        throw new InvalidOperationException("the engine accepted no record");
    }

    private static void TaggedValues(JET_SESID session, JET_DBID database)
    {
        EseTable table = EseTable.Create(session, database, "Tagged")
            .PrimaryId()
            .Column("MvLong", JET_coltyp.Long, EseTable.MultiValued, 4)
            .Column("MvBin", JET_coltyp.Binary, EseTable.MultiValued, 100)
            .Unicode("MvText", EseTable.MultiValued, 50)
            .Column("MvLB", JET_coltyp.LongBinary, EseTable.MultiValued)
            .Unicode("MvLT", EseTable.MultiValued | EseTable.Compressed, type: JET_coltyp.LongText)
            .Column("ZLBin", JET_coltyp.Binary, EseTable.Tagged, 50)
            .Unicode("ZLLT", EseTable.Tagged, type: JET_coltyp.LongText)
            .PrimaryIndex("+Id")
            .Index("ixMvText", "+MvText")
            .Index("ixMvLong", "+MvLong");
        int[] counts = [0, 1, 2, 3, 10];
        session.InBatches(Enumerable.Range(1, 25), 1, i => table.Insert(() =>
        {
            table.Set("Id", i);
            for (int k = 0; k < counts[i % 5]; k++)
            {
                table.Append("MvLong", (i * 1000) + k);
                table.Append("MvBin", Pattern(i + k, 100, 3));
                table.Append("MvText", Encoding.Unicode.GetBytes($"mt{i}-{k}-ü"));
            }

            for (int k = 0; k < i % 4; k++)
            {
                table.Append("MvLB", Pattern(i + k, k % 2 == 0 ? 10 + (k * 5) : 2100 + (k * 37), 13));
            }

            for (int k = 0; k < i % 3; k++)
            {
                table.Append("MvLT", Encoding.Unicode.GetBytes(new string((char)('a' + k), 3000)));
            }

            NothingNullOrEmpty("ZLBin", i % 3);
            NothingNullOrEmpty("ZLLT", (i + 1) % 3);
        }));

        void NothingNullOrEmpty(string column, int choice)
        {
            if (choice != 0)
            {
                table.Set(column, choice == 1 ? null : []);
            }
        }
    }

    /// <summary>100 rows, then four more columns, then 100 rows; each default is left, replaced or set to NULL.</summary>
    private static void Defaults(JET_SESID session, JET_DBID database)
    {
        EseTable table = EseTable.Create(session, database, "Defaults")
            .PrimaryId()
            .Column("DFix", JET_coltyp.Long, EseTable.Fixed, 4, defaultValue: BitConverter.GetBytes(42))
            .Column("DVar", JET_coltyp.Text, EseTable.Variable, 50, JET_CP.Unicode, Encoding.Unicode.GetBytes("dflt"))
            .Column("DTag", JET_coltyp.LongText, EseTable.Tagged, 0, JET_CP.Unicode, Encoding.Unicode.GetBytes("tagged-default"))
            .Column("DBin", JET_coltyp.Binary, EseTable.Variable, 8, defaultValue: [1, 2, 3, 4, 5, 6, 7, 8])
            .PrimaryIndex("+Id");
        session.InBatches(Enumerable.Range(1, 100), 1, i => table.Insert(() => Fill(i)));
        table.Column("NewFixDef", JET_coltyp.Long, EseTable.Fixed, 4, defaultValue: BitConverter.GetBytes(7))
            .Column("NewFixNoDef", JET_coltyp.Long, EseTable.Fixed, 4)
            .Unicode("NewVar", EseTable.Variable, 40)
            .Unicode("NewTag", EseTable.Tagged, type: JET_coltyp.LongText);
        session.InBatches(Enumerable.Range(101, 100), 1, i => table.Insert(() =>
        {
            Fill(i);
            if (i % 2 == 0)
            {
                table.Set("NewFixNoDef", i);
            }

            if (i % 4 == 1)
            {
                table.Set("NewVar", $"nv{i}");
            }

            if (i % 5 == 0)
            {
                table.Set("NewTag", $"nt{i}");
            }
        }));

        void Fill(int i)
        {
            table.Set("Id", i);
            if (i % 3 == 1)
            {
                table.Set("DFix", i * 2);
                table.Set("DVar", $"set-{i}");
                table.Set("DTag", $"tagset-{i}");
                table.Set("DBin", Pattern(i, 8, 1));
            }
            else if (i % 3 == 2)
            {
                Array.ForEach(["DFix", "DVar", "DTag", "DBin"], column => table.Set(column, (byte[]?)null));
            }
        }
    }

    private static void Templates(JET_SESID session, JET_DBID database)
    {
        var template = new JET_TABLECREATE
        {
            szTableName = "Tmpl",
            ulPages = 16,
            ulDensity = 100,
            rgcolumncreate =
            [
                New("TKey", JET_coltyp.Long, EseTable.Fixed | ColumndefGrbit.ColumnNotNULL, 4),
                New("TVar", JET_coltyp.Text, EseTable.Variable, 50, JET_CP.Unicode),
                New("TTag", JET_coltyp.LongText, EseTable.Tagged, 0, JET_CP.Unicode),
            ],
            cColumns = 3,
            rgindexcreate = [new JET_INDEXCREATE { szIndexName = "primary", szKey = "+TKey\0\0", cbKey = 7, grbit = CreateIndexGrbit.IndexPrimary, ulDensity = 100 }],
            cIndexes = 1,
            grbit = CreateTableColumnIndexGrbit.TemplateTable,
        };
        Api.JetCreateTableColumnIndex3(session, database, template);
        Api.JetCloseTable(session, template.tableid);

        Derive("DerivedA",
            [New("AFix", JET_coltyp.Long, EseTable.Fixed, 4), New("AVar", JET_coltyp.Binary, EseTable.Variable, 30), New("ATag", JET_coltyp.Long, EseTable.Tagged, 4)],
            (table, i) =>
            {
                table.Set("AFix", i * 3);
                table.Set("AVar", Pattern(i, 30, 9));
                if (i % 3 == 0)
                {
                    table.Set("ATag", i);
                }
            });
        Derive("DerivedB",
            [New("BFix", JET_coltyp.Short, EseTable.Fixed, 2), New("BVar", JET_coltyp.Text, EseTable.Variable, 20, JET_CP.ASCII), New("BTag", JET_coltyp.Binary, EseTable.Tagged, 16)],
            (table, i) =>
            {
                table.Set("BFix", BitConverter.GetBytes((short)(i - 25)));
                table.Set("BVar", Encoding.ASCII.GetBytes($"bv{i}"));
                if (i % 4 == 0)
                {
                    table.Set("BTag", Pattern(i, 16, 5));
                }
            });

        static JET_COLUMNCREATE New(string name, JET_coltyp type, ColumndefGrbit options, int size, JET_CP codePage = JET_CP.None) =>
            new() { szColumnName = name, coltyp = type, grbit = options, cbMax = size, cp = codePage };

        void Derive(string name, JET_COLUMNCREATE[] columns, Action<EseTable, int> fill)
        {
            Api.JetCreateTableColumnIndex3(session, database, new JET_TABLECREATE
            {
                szTableName = name,
                szTemplateTableName = "Tmpl",
                ulPages = 16,
                ulDensity = 100,
                rgcolumncreate = columns,
                cColumns = columns.Length,
            });
            EseTable table = EseTable.Open(session, database, name);
            session.InBatches(Enumerable.Range(1, 50), 1, i => table.Insert(() =>
            {
                table.Set("TKey", i);
                table.Set("TVar", $"tv{i}-Ærø");
                if (i % 2 == 0)
                {
                    table.Set("TTag", new string('T', 2500 + i));
                }

                fill(table, i);
            }));
        }
    }

    private static void DeletedRows(JET_SESID session, JET_DBID database)
    {
        EseTable table = EseTable.Create(session, database, "Deleted").PrimaryId().Column("Pay", JET_coltyp.Binary, EseTable.Variable, 100).PrimaryIndex("+Id");
        session.InBatches(Enumerable.Range(1, 2000), 500, i => table.Insert(() =>
        {
            table.Set("Id", i);
            table.Set("Pay", Pattern(i, 100, 3));
        }));
        session.InBatches(Enumerable.Range(500, 1001), 1001, table.Delete);
    }

    /// <summary>20 rows that repeat: the smallest value of every column, the largest, one between, and NULL.</summary>
    private static void Types(JET_SESID session, JET_DBID database)
    {
        EseTable table = EseTable.Create(session, database, "Types")
            .PrimaryId()
            .Column("cBit", JET_coltyp.Bit, EseTable.Fixed, 1)
            .Column("cUByte", JET_coltyp.UnsignedByte, EseTable.Fixed, 1)
            .Column("cShort", JET_coltyp.Short, EseTable.Fixed, 2)
            .Column("cUShort", VistaColtyp.UnsignedShort, EseTable.Fixed, 2)
            .Column("cLong", JET_coltyp.Long, EseTable.Fixed, 4)
            .Column("cULong", VistaColtyp.UnsignedLong, EseTable.Fixed, 4)
            .Column("cLL", VistaColtyp.LongLong, EseTable.Fixed, 8)
            .Column("cULL", EseTable.UnsignedLongLong, EseTable.Fixed, 8)
            .Column("cCur", JET_coltyp.Currency, EseTable.Fixed, 8)
            .Column("cSingle", JET_coltyp.IEEESingle, EseTable.Fixed, 4)
            .Column("cDouble", JET_coltyp.IEEEDouble, EseTable.Fixed, 8)
            .Column("cDT", JET_coltyp.DateTime, EseTable.Fixed, 8)
            .Column("cGuid", VistaColtyp.GUID, EseTable.Fixed, 16)
            .Column("cBinFix", JET_coltyp.Binary, EseTable.Fixed, 16)
            .Unicode("cTxtFixU", EseTable.Fixed, 10)
            .Column("cTxtFixA", JET_coltyp.Text, EseTable.Fixed, 10, JET_CP.ASCII)
            .Unicode("TxtVarU", EseTable.Variable, 200)
            .Column("cBinVar", JET_coltyp.Binary, EseTable.Variable, 40)
            .Unicode("cLT", EseTable.Variable, type: JET_coltyp.LongText)
            .Column("cLB", JET_coltyp.LongBinary, EseTable.Variable)
            .Column("AutoInc", JET_coltyp.Long, EseTable.Fixed | ColumndefGrbit.ColumnAutoincrement, 4)
            .Column("Ver", JET_coltyp.Long, EseTable.Fixed | ColumndefGrbit.ColumnVersion, 4)
            .Column("Esc", JET_coltyp.Long, EseTable.Fixed | ColumndefGrbit.ColumnEscrowUpdate, 4, defaultValue: BitConverter.GetBytes(0))
            .PrimaryIndex("+Id")
            .Index("ixTxt", "+TxtVarU")
            .Index("ixMulti", "+cShort\0-cLong");
        session.InBatches(Enumerable.Range(0, 20), 1, k => table.Insert(() =>
        {
            table.Set("Id", k + 1);
            foreach ((string column, byte[] smallest, byte[] largest, byte[] between) in TypeValues(k))
            {
                table.Set(column, (k % 4) switch { 0 => smallest, 1 => largest, 2 => between, _ => null });
            }
        }));
        foreach (int id in Enumerable.Range(1, 20).Where(id => id % 2 == 0 || id % 4 == 3))
        {
            session.Transaction(() =>
            {
                table.Seek(id);
                table.Escrow("Esc", id % 4 == 0 ? -3 : 5);
            });
        }
    }

    private static (string Column, byte[] Smallest, byte[] Largest, byte[] Between)[] TypeValues(int k) =>
    [
        ("cBit", [0], [0xFF], [0xFF]),
        ("cUByte", [0], [0xFF], [17]),
        ("cShort", BitConverter.GetBytes(short.MinValue), BitConverter.GetBytes(short.MaxValue), BitConverter.GetBytes((short)-1)),
        ("cUShort", [0, 0], [0xFF, 0xFF], BitConverter.GetBytes((ushort)300)),
        ("cLong", BitConverter.GetBytes(int.MinValue), BitConverter.GetBytes(int.MaxValue), BitConverter.GetBytes(-12345)),
        ("cULong", BitConverter.GetBytes(0u), BitConverter.GetBytes(uint.MaxValue), BitConverter.GetBytes(4000000000u)),
        ("cLL", BitConverter.GetBytes(long.MinValue), BitConverter.GetBytes(long.MaxValue), BitConverter.GetBytes(-9999999999L)),
        ("cULL", BitConverter.GetBytes(0UL), BitConverter.GetBytes(ulong.MaxValue), BitConverter.GetBytes(1UL << 40)),
        ("cCur", BitConverter.GetBytes(long.MinValue), BitConverter.GetBytes(long.MaxValue), BitConverter.GetBytes(-5L)),
        ("cSingle", BitConverter.GetBytes(float.MinValue), BitConverter.GetBytes(float.MaxValue), BitConverter.GetBytes(-0.5f)),
        ("cDouble", BitConverter.GetBytes(double.MinValue), BitConverter.GetBytes(double.MaxValue), BitConverter.GetBytes(-0.0001)),
        ("cDT", Date(1900, 1, 1), Date(9999, 12, 31), Date(1970, 6, 15)),
        ("cGuid", new byte[16], Guid.AllBitsSet.ToByteArray(), new Guid(k, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10).ToByteArray()),
        ("cBinFix", new byte[16], Guid.AllBitsSet.ToByteArray(), Pattern(k, 16, 3)),
        ("cTxtFixU", Encoding.Unicode.GetBytes("AAAAA"), Encoding.Unicode.GetBytes("ZZZZZ"), Encoding.Unicode.GetBytes("Ærø-ψ")),
        ("cTxtFixA", Encoding.ASCII.GetBytes("0123456789"), Encoding.ASCII.GetBytes("abcdefghij"), Encoding.Latin1.GetBytes("éééééééééé")),
        ("TxtVarU", [], Encoding.Unicode.GetBytes(new string('x', 100)), Encoding.Unicode.GetBytes($"名前-{k}")),
        ("cBinVar", [], Pattern(k, 40, 5), [0x7F]),
        ("cLT", Encoding.Unicode.GetBytes("small"), Encoding.Unicode.GetBytes(new string('L', 6000)), Encoding.Unicode.GetBytes($"mid-{k}")),
        ("cLB", Pattern(k, 10, 3), Pattern(k, 3000, 5), []),
    ];

    private static byte[] Date(int year, int month, int day) => BitConverter.GetBytes(new DateTime(year, month, day).ToOADate());
}
