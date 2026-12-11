using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using EseNT.Core.Keys;
using EseNT.Core.Records;
using EseNT.Core.Schema;
using EseNT.Core.Values;

namespace EseNT.Core.Tests;

/// <summary>The public reading API on one sample database and on the database with engine-written Unicode and typed index keys.</summary>
public class ApiTests
{
    private static EseDatabase OpenSample()
    {
        return EseDatabase.Open(TestData.Database("edge_p4096"));
    }

    private static EseDatabase OpenEngineKeys()
    {
        return EseDatabase.Open(TestData.Database(TestData.EngineKeys));
    }

    [Fact]
    public void ReadRows_DefaultDefersLongValues_MaterializedDoesNot()
    {
        using EseDatabase db = OpenSample();
        foreach (TableDef table in db.UserTables)
        {
            List<Row> lazy = [.. db.ReadRows(table)];
            List<Row> full = [.. db.ReadRows(table, EseReadOptions.Materialized)];
            Assert.Equal(full.Count, lazy.Count);
            Assert.DoesNotContain(full, r => r.Values.Any(v => v is EseLongValue));
            for (int i = 0; i < full.Count; i++)
            {
                Assert.Equal(full[i].Key, lazy[i].Key);
                for (int c = 0; c < table.Columns.Count; c++)
                {
                    if (lazy[i].Values[c] is EseLongValue lv)
                    {
                        using Stream stream = lv.OpenRead();
                        Assert.Equal(lv.Size, stream.Length);
                        AssertSameValue(full[i].Values[c], lv.GetValue());
                    }
                }
            }
        }
    }

    [Fact]
    public void FindRowByValues_FindsEveryRowOfATableWithAPrimaryKey()
    {
        using EseDatabase db = OpenSample();
        int found = 0;
        foreach (TableDef table in db.UserTables.Where(t => t.PrimaryIndex is { } pk && EseKey.CanMake(t, pk)))
        {
            IndexDef pk = table.PrimaryIndex!;
            foreach (Row row in db.ReadRows(table, EseReadOptions.Materialized).Take(200))
            {
                object?[] values = [.. pk.Segments.Select(s => row.Values[table.Columns.IndexOf(Checks.Column(table, s.ColumnId))])];
                Assert.Equal(row.Key, db.MakeKey(table, pk, values));
                Assert.True(db.TryFindRowByValues(table, out Row again, values));
                Assert.Equal(row.Key, again.Key);
                found++;
            }
        }

        Assert.True(found > 0);
    }

    [Fact]
    public void Projection_ReturnsOnlyTheColumnsAsked_InOrder()
    {
        using EseDatabase db = OpenSample();
        TableDef table = db.UserTables.First(t => t.Columns.Count >= 2 && db.ReadRows(t).Any());
        ColumnDef[] columns = [table.Columns[^1], table.Columns[0]];
        Row full = db.ReadRows(table, EseReadOptions.Materialized).First();
        Row part = db.ReadRows(table, EseReadOptions.Materialized with { Columns = columns }).First();
        Assert.Equal(2, part.Values.Length);
        AssertSameValue(full.Values[^1], part.Values[0]);
        AssertSameValue(full.Values[0], part.Values[1]);
        AssertSameValue(full.Values[0], part[table.Columns[0].Name]);
    }

    [Fact]
    public void UnicodeKey_WithoutSortTable_IsRefused_NotGuessed()
    {
        using EseDatabase db = OpenEngineKeys();
        TableDef table = db.Tables.First(t => t.Name == "U");
        Assert.True(table.TryFindIndex("ixLong", out IndexDef? index));
        Assert.False(table.TryFindIndex("no such index", out _));
        Assert.False(db.CanMakeKey(table, index));
        Assert.False(db.TryMakeKey(table, index, out _, "abc"));
        Assert.NotNull(EseKey.Obstacle(table, index));
        Assert.Throws<EseUnsupportedException>(() => db.MakeKey(table, index, "abc"));
        Assert.Equal("en-US", index.LocaleName);
        Assert.Equal(SortKeyFlags.EseDefault, index.LCMapFlags);
        Assert.NotEqual(Guid.Empty, index.SortId);
    }

    [Fact]
    public void UnicodeKey_WithSortTable_FindsRowsByText()
    {
        using EseDatabase db = OpenEngineKeys();
        using (FileStream nls = File.OpenRead(TestData.SortTablePath))
        {
            db.SortTable = EseSortTable.Load(nls);
        }

        TableDef table = db.Tables.First(t => t.Name == "P");
        Assert.True(db.CanMakeKey(table, table.PrimaryIndex!), EseKey.Obstacle(table, table.PrimaryIndex!, db.SortTable));
        int n = 0;
        foreach (Row row in db.ReadRows(table).Take(500))
        {
            object? text = row["K"];
            Assert.True(db.TryFindRowByValues(table, out Row again, text));
            Assert.Equal(row.Key, again.Key);
            Assert.Contains(db.FindRows(table, "K", text), r => r.Key.AsSpan().SequenceEqual(row.Key));
            n++;
        }

        Assert.True(n >= 100, $"only {n} rows in table P");
    }

    [Fact]
    public void FindRows_UsesAnIndexOrAScan_WithTheSameResult()
    {
        using EseDatabase db = OpenEngineKeys();
        TableDef table = db.Tables.First(t => t.Name == "K");
        List<Row> all = [.. db.ReadRows(table, EseReadOptions.Materialized)];
        foreach (string name in new[] { "G", "US", "D", "C", "CY" })
        {
            Assert.True(table.TryFindColumn(name, out ColumnDef? column));
            int ordinal = table.GetOrdinal(name);
            object? value = all.Select(r => r.Values[ordinal]).First(v => v is not null);
            // Exact means the same stored bits: 0.0 and -0.0 are different values (and different index keys).
            int expected = all.Count(r => r.Values[ordinal] is double d && value is double w
                ? BitConverter.DoubleToInt64Bits(d) == BitConverter.DoubleToInt64Bits(w)
                : Equals(r.Values[ordinal], value));
            Assert.Equal(expected, db.FindRows(table, column, value).Count());
            Assert.Equal(all.Count(r => r.Values[ordinal] is null), db.FindRows(table, name, null).Count());
        }

        // A value of another type is converted the same way with an index (US, LL, D) and without (C).
        foreach (string name in new[] { "US", "LL", "D", "UL", "C" })
        {
            int ordinal = table.GetOrdinal(name);
            object? stored = all.Select(r => r.Values[ordinal]).FirstOrDefault(v => v is not null && Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture) is >= 0 and < 30000 && Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture) == Math.Floor(Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture)));
            if (stored is null)
            {
                continue;
            }

            int asInt = Convert.ToInt32(stored, System.Globalization.CultureInfo.InvariantCulture);
            int expected = db.FindRows(table, name, stored).Count();
            Assert.True(expected > 0);
            Assert.Equal(expected, db.FindRows(table, name, asInt).Count());
            Assert.Equal(expected, db.FindRows(table, name, asInt.ToString(System.Globalization.CultureInfo.InvariantCulture)).Count());
            Assert.Equal(expected, db.FindRows(table, name, (decimal)asInt).Count());
        }

        // A value that cannot be a value of the column is refused, with an index or without.
        Assert.Throws<ArgumentException>(() => db.FindRows(table, "US", "not a number"));
        Assert.Throws<ArgumentException>(() => db.FindRows(table, "C", "not a number"));
        Assert.Throws<ArgumentException>(() => db.FindRows(table, "US", 70000));
        Assert.Throws<ArgumentException>(() => db.FindRows(table, "C", new byte[] { 1 }));
        Assert.Equal(db.FindRows(table, "G", all.Select(r => r["G"]).First(v => v is not null)).Count(),
            db.FindRows(table, "G", all.Select(r => r["G"]).First(v => v is not null)!.ToString()).Count());

        Assert.True(table.TryFindColumn("G", out ColumnDef? g) && db.TryFindIndexFor(table, g, out _));
        Assert.True(table.TryFindColumn("C", out ColumnDef? c) && !db.TryFindIndexFor(table, c, out _));
        Assert.False(table.TryFindColumn("no such column", out _));
        Assert.False(db.TryFindTable("no such table", out _));
        Assert.True(db.TryFindTable(table.Name.ToUpperInvariant(), out TableDef? same) && ReferenceEquals(same, table));
        Assert.Throws<EseUnsupportedException>(() => db.FindRows(table, "C", 1, exact: false));
        Assert.Throws<ArgumentException>(() => db.FindRows(table, "NoSuchColumn", 1));
    }

    private static void AssertSameValue(object? expected, object? actual)
    {
        switch (expected, actual)
        {
            case (byte[] a, byte[] b):
                Assert.True(a.AsSpan().SequenceEqual(b));
                break;
            case (object?[] a, object?[] b):
                Assert.Equal(a.Length, b.Length);
                for (int i = 0; i < a.Length; i++)
                {
                    AssertSameValue(a[i], b[i] is EseLongValue lv ? lv.GetValue() : b[i]);
                }

                break;
            default:
                Assert.Equal(expected, actual);
                break;
        }
    }
}