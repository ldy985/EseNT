using EseNT.Core.Enums;
using EseNT.Testing;
using Microsoft.Isam.Esent.Interop;
using Microsoft.Isam.Esent.Interop.Vista;
using Microsoft.Isam.Esent.Interop.Windows8;

namespace EseNT.SampleGenerator.Databases;

/// <summary>Index keys: Unicode text by locale, sort flags and key length limits, every column type in both directions, a text primary key, and text of an odd length.</summary>
internal static class KeyDatabase
{
    private const int TypedRows = 500;
    private const int PrimaryKeyRows = 600;

    /// <summary>JET_bitIndexKeyMost, JET_bitIndexUnicode and JET_bitIndexSortNullsHigh (esent.h).</summary>
    private const CreateIndexGrbit KeyMost = (CreateIndexGrbit)0x8000;
    private const CreateIndexGrbit UnicodeIndex = (CreateIndexGrbit)0x800;
    private const CreateIndexGrbit NullsHigh = (CreateIndexGrbit)0x400;

    private const SortKeyFlags KeyOnly = SortKeyFlags.SortKey;
    private const SortKeyFlags Default = SortKeyFlags.EseDefault;

    private static readonly (string Name, string Key, string Locale, SortKeyFlags Flags, int KeyMost, int SegmentMost)[] TextIndexes =
    [
        ("ixOld", "+T", "en-US", Default, 0, 0),   // the default key limit of 255: the text is cut at 256 bytes
        ("ixLong", "+T", "en-US", Default, 1000, 0),
        ("ixVar", "+T", "en-US", Default, 600, 40),
        ("ixDesc", "-T", "en-US", Default, 300, 0),
        ("ixTwo", "+N\0+T", "en-US", Default, 0, 0),
        ("ixTwoBack", "+T\0+N", "en-US", Default, 500, 60),
        ("ixCase", "+T", "en-US", KeyOnly, 400, 0),
        ("ixString", "+T", "en-US", KeyOnly | SortKeyFlags.StringSort, 400, 0),
        ("ixNoMark", "+T", "en-US", Default | SortKeyFlags.IgnoreNonSpace, 400, 0),
        ("ixNoSym", "+T", "en-US", Default | SortKeyFlags.IgnoreSymbols, 400, 0),
        ("ixKana", "+T", "ja-JP", KeyOnly | SortKeyFlags.IgnoreKanaType, 400, 0),
        ("ixHu", "+T", "hu-HU", Default, 400, 0),
        ("ixFr", "+T", "fr-CA", Default, 400, 0),
        ("ixSv", "+T", "sv-SE", Default, 400, 0),
        ("ixJa", "+T", "ja-JP", Default, 400, 0),
        ("ixKo", "+T", "ko-KR", Default, 400, 0),
        ("ixZh", "+T", "zh-TW", Default, 400, 0),
        ("ixTr", "+T", "tr-TR", Default, 400, 0),
        ("ixTrLing", "+T", "tr-TR", Default | SortKeyFlags.LinguisticCasing, 400, 0),
        ("ixHr", "+T", "hr-HR", Default, 400, 0),
        ("ixEs", "+T", "es-ES_tradnl", Default, 400, 0),
        ("ixDe", "+T", "de-DE_phoneb", Default, 400, 0),
    ];

    public static void Clean(BuildContext context)
    {
        Engine engine = context.Start();
        JET_DBID database = engine.CreateDatabase();
        var random = new Random(11);
        List<byte[]> texts = Texts(random);
        TextKeys(engine.Session, database, texts);
        TypedKeys(engine.Session, database, random);
        TextPrimaryKey(engine.Session, database, texts);
        OddLengthText(engine.Session, database);
        engine.Stop();
    }

    /// <summary>A spread of the sort key strings, strings long enough for the key limits, and some with an odd number of bytes.</summary>
    private static List<byte[]> Texts(Random random)
    {
        string[] all = [.. SortKeyCorpus.Strings(seed: 5)];
        var texts = new List<string>();
        for (int i = 0; i < all.Length; i += all.Length / 150)
        {
            texts.Add(all[i]);
        }

        texts.AddRange(all[^300..]);
        for (int i = 0; i < 120; i++)
        {
            int length = random.Next(50, 700);
            string text = "";
            while (text.Length < length)
            {
                text += all[^(1 + random.Next(60000))];
            }

            texts.Add(text);
        }

        List<byte[]> bytes = [.. texts.Select(text => System.Runtime.InteropServices.MemoryMarshal.AsBytes(text.AsSpan()).ToArray())];
        for (int i = 0; i < 40; i++)
        {
            bytes.Add([.. bytes[random.Next(bytes.Count)], (byte)random.Next(256)]);
        }

        return bytes;
    }

    private static void TextKeys(JET_SESID session, JET_DBID database, List<byte[]> texts)
    {
        EseTable table = EseTable.Create(session, database, "U")
            .Column("Id", JET_coltyp.Long, EseTable.Fixed | ColumndefGrbit.ColumnAutoincrement)
            .Column("N", JET_coltyp.Long, EseTable.Fixed)
            .Unicode("T", EseTable.Tagged, type: JET_coltyp.LongText)
            .PrimaryIndex("+Id");
        session.InBatches(Enumerable.Range(0, texts.Count), 2000, i => table.Insert(() =>
        {
            table.Set("N", i % 7);
            if (i % 97 != 0)
            {
                table.Set("T", texts[i]);
            }
        }));
        foreach ((string name, string key, string locale, SortKeyFlags flags, int keyMost, int segmentMost) in TextIndexes)
        {
            session.Transaction(() => Windows8Api.JetCreateIndex4(session, table.Id,
            [
                new JET_INDEXCREATE
                {
                    szIndexName = name,
                    szKey = key + "\0\0",
                    cbKey = key.Length + 2,
                    ulDensity = 100,
                    grbit = UnicodeIndex | (keyMost != 0 ? KeyMost : CreateIndexGrbit.None),
                    cbKeyMost = keyMost,
                    cbVarSegMac = segmentMost,
                    pidxUnicode = new JET_UNICODEINDEX { szLocaleName = locale, dwMapFlags = (uint)flags },
                },
            ], 1));
        }
    }

    private static void TypedKeys(JET_SESID session, JET_DBID database, Random random)
    {
        float[] floats = [0f, -0f, 1f, -1f, float.NaN, float.PositiveInfinity, float.NegativeInfinity, float.Epsilon, -float.Epsilon, float.MaxValue, float.MinValue, 1.5e-40f];
        double[] doubles = [0d, -0d, 1d, -1d, double.NaN, double.PositiveInfinity, double.NegativeInfinity, double.Epsilon, -double.Epsilon, double.MaxValue, double.MinValue, 4.9e-320];

        // The first rows hold the special values of a type, the others random bytes, which cover its whole range.
        (string Name, JET_coltyp Type, int Size, byte[][] Special, int NullEvery)[] columns =
        [
            ("G", VistaColtyp.GUID, 16, [new byte[16], Guid.AllBitsSet.ToByteArray()], 11),
            ("F", JET_coltyp.IEEESingle, 4, [.. floats.Select(BitConverter.GetBytes)], 13),
            ("D", JET_coltyp.IEEEDouble, 8, [.. doubles.Select(BitConverter.GetBytes)], 7),
            ("US", VistaColtyp.UnsignedShort, 2, [[0, 0], [1, 0], [0xFF, 0x7F], [0xFF, 0xFF]], 17),
            ("UL", VistaColtyp.UnsignedLong, 4, [BitConverter.GetBytes(0u), BitConverter.GetBytes(1u), BitConverter.GetBytes(0x80000000u), BitConverter.GetBytes(uint.MaxValue)], 19),
            ("LL", VistaColtyp.LongLong, 8, [BitConverter.GetBytes(0L), BitConverter.GetBytes(-1L), BitConverter.GetBytes(long.MinValue), BitConverter.GetBytes(long.MaxValue)], 23),
            ("ULL", EseTable.UnsignedLongLong, 8, [BitConverter.GetBytes(0UL), BitConverter.GetBytes(1UL << 63), BitConverter.GetBytes(ulong.MaxValue)], 29),
            ("CY", JET_coltyp.Currency, 8, [], 31),
            ("DT", JET_coltyp.DateTime, 8, [.. doubles.Select(BitConverter.GetBytes)], 37),
            ("UB", JET_coltyp.UnsignedByte, 1, [], 41),
            ("SH", JET_coltyp.Short, 2, [], 43),
        ];
        EseTable table = EseTable.Create(session, database, "K").Column("Id", JET_coltyp.Long, EseTable.Fixed | ColumndefGrbit.ColumnAutoincrement);
        foreach ((string name, JET_coltyp type, _, _, _) in columns)
        {
            table.Column(name, type, EseTable.Variable);
        }

        table.Column("C", JET_coltyp.Long, EseTable.Variable).PrimaryIndex("+Id");
        session.InBatches(Enumerable.Range(0, TypedRows), TypedRows, i => table.Insert(() =>
        {
            foreach ((string name, _, int size, byte[][] special, int nullEvery) in columns)
            {
                byte[] value = new byte[size];
                random.NextBytes(value);
                if (i % nullEvery != nullEvery - 1)
                {
                    table.Set(name, i < special.Length ? special[i] : value);
                }
            }

            if (i % 3 != 2)
            {
                table.Set("C", i);
            }
        }));

        foreach (string name in (string[])["G", "F", "D", "US", "UL", "LL", "ULL"])
        {
            table.Index($"k{name}", $"+{name}").Index($"k{name}d", $"-{name}");
        }

        table.Index("kCYa", "+CY").Index("kDTa", "+DT").Index("kUBd", "-UB").Index("kSHd", "-SH");
        table.Index("kHighD", "+D", NullsHigh)
            .Index("kHighGd", "-G\0+US", NullsHigh)
            .Index("kMany", "+US\0-G\0+F\0+ULL\0-D")
            .Index("kIgnNull", "+G", CreateIndexGrbit.IndexIgnoreNull)
            .Index("kIgnAny", "+F\0+D", CreateIndexGrbit.IndexIgnoreAnyNull);
        ConditionalIndex("kCondNull", "+UL", ConditionalColumnGrbit.ColumnMustBeNull);
        ConditionalIndex("kCondSet", "+LL\0+F", ConditionalColumnGrbit.ColumnMustBeNonNull);

        void ConditionalIndex(string name, string key, ConditionalColumnGrbit condition) => session.Transaction(() => Api.JetCreateIndex2(session, table.Id,
        [
            new JET_INDEXCREATE
            {
                szIndexName = name,
                szKey = key + "\0\0",
                cbKey = key.Length + 2,
                ulDensity = 100,
                rgconditionalcolumn = [new JET_CONDITIONALCOLUMN { szColumnName = "C", grbit = condition }],
                cConditionalColumn = 1,
            },
        ], 1));
    }

    private static void TextPrimaryKey(JET_SESID session, JET_DBID database, List<byte[]> texts)
    {
        EseTable table = EseTable.Create(session, database, "P").Unicode("K", EseTable.Variable, 254).Column("V", JET_coltyp.Long, EseTable.Variable).PrimaryIndex("+K", "pk");
        int row = 0;
        session.Transaction(() =>
        {
            foreach (byte[] text in texts.Where(t => t.Length is > 0 and <= 254 && t.Length % 2 == 0).Take(PrimaryKeyRows))
            {
                // Different strings can have the same key; the engine refuses the second.
                if (table.TryInsert(() =>
                    {
                        table.Set("K", text);
                        table.Set("V", row);
                    }))
                {
                    row++;
                }
            }
        });
    }

    /// <summary>Indexed Unicode text of two, one and three bytes; the engine decides which of them it accepts.</summary>
    private static void OddLengthText(JET_SESID session, JET_DBID database)
    {
        EseTable table = EseTable.Create(session, database, "O").Unicode("T", EseTable.Variable).Index("ixT", "+T");
        foreach (byte[] text in (byte[][])[[0x41, 0], [0x41], [0x41, 0, 0x42]])
        {
            session.Transaction(() => table.TryInsert(() => table.Set("T", text)));
        }
    }
}
