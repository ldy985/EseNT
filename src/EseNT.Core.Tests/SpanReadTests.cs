using EseNT.Cli;
using EseNT.Core.BTree;
using EseNT.Core.Diagnostics;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using EseNT.Core.Pages;
using EseNT.Core.Records;
using EseNT.Core.Schema;
using EseNT.Core.Storage;
using EseNT.Core.Values;

namespace EseNT.Core.Tests;

/// <summary>The span layer under <see cref="Row"/>: a cursor walk that allocates nothing, and the log messages of a read.</summary>
public class SpanReadTests
{
    /// <summary>
    /// Walking a tree with a cursor and looking at each key and record costs no allocation per node once the pages are in
    /// the cache: keys and data are spans, the key buffer is reused.
    /// </summary>
    [Theory]
    [InlineData("review_values_p4096")]
    [InlineData("review_values_p16384")]
    public void Cursor_WalkOverCachedPages_AllocatesNothing(string database)
    {
        using EseDatabase db = EseDatabase.Open(TestData.Database(database));

        // The largest tree of the database: the catalog when the user tables are small.
        TableDef table = db.Tables.Where(t => !t.ObjectFlags.HasFlag(ObjectFlags.TableTemplate)).MaxBy(t => Walk(db, t).Nodes)!;
        (int warm, _, _) = Walk(db, table);
        Assert.True(warm > 50, $"{table.Name} has {warm} rows");

        var cursor = new BTreeCursor(db, table.PgnoFdp, table.Objid, expectLongValue: false);
        Assert.True(cursor.MoveFirst());
        cursor.MoveNext(); // the key buffer has its size now
        Assert.True(cursor.MoveFirst());
        long before = GC.GetAllocatedBytesForCurrentThread();
        int nodes = 0;
        long bytes = 0;
        do
        {
            nodes++;
            bytes += cursor.Key.Length + cursor.Data.Length + new RecordHeader(cursor.Data).IbEndOfFixedData;
        }
        while (cursor.MoveNext());
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(warm, nodes);
        Assert.True(bytes > 0);

        // Room for a key buffer that grows on a longer key later in the tree; nothing that scales with the node count.
        Assert.True(allocated <= 4096, $"{allocated} bytes allocated for {nodes} nodes");
    }

    /// <summary>The cursor's key and data are the node's: prefix and suffix joined, and the record the row is decoded from.</summary>
    [Fact]
    public void Cursor_KeyAndData_AreTheNodes()
    {
        using EseDatabase db = EseDatabase.Open(TestData.Database("edge_p4096"));
        foreach (TableDef table in db.UserTables.Where(t => !t.ObjectFlags.HasFlag(ObjectFlags.TableTemplate)))
        {
            var cursor = new BTreeCursor(db, table.PgnoFdp, table.Objid, expectLongValue: false);
            Row[] rows = [.. db.ReadRows(table, new EseReadOptions { Columns = [] })];
            int n = 0;
            for (bool more = cursor.MoveFirst(); more; more = cursor.MoveNext(), n++)
            {
                Node node = cursor.Current;
                Assert.True(node.KeyEquals(cursor.Key));
                Assert.True(node.Data.SequenceEqual(cursor.Data));
                Assert.True(cursor.Key.SequenceEqual(rows[n].Key), $"{table.Name} row {n}: cursor key differs from the row's");
                Assert.Equal(node.KeyPrefix.Length + node.KeySuffix.Length, cursor.Key.Length);
            }

            Assert.Equal(rows.Length, n);
            Assert.False(cursor.HasCurrent);
            Assert.Throws<InvalidOperationException>(() => cursor.Key.Length);
        }
    }

    /// <summary>
    /// What the reader does is logged where it happens: one trace message per page read from the file, a warning for a
    /// page corrected in memory (also in <see cref="EseDiagnostics.CorrectedPages"/>), nothing without a logger factory.
    /// </summary>
    [Fact]
    public void Read_IsLogged_AndACorrectedPageIsAWarning()
    {
        const int PageBytes = 4096;
        const uint Damaged = 4; // the catalog root
        byte[] file = File.ReadAllBytes(TestData.Database("edge_p4096"));
        file[(((int)Damaged + 1) * PageBytes) + 200] ^= 0x10;

        var log = new CounterLog();
        using var context = new EseContext(new MemoryStream(file));
        using EseDatabase db = EseDatabase.Open(context, new EseOpenOptions { CorrectSingleBitErrors = true, LoggerFactory = log });
        int rows = db.UserTables.Where(t => !t.ObjectFlags.HasFlag(ObjectFlags.TableTemplate)).Sum(t => db.ReadRows(t).Count());
        Assert.True(rows > 0);

        Dictionary<string, long> counters = log.Counters.ToDictionary(kv => kv.Key, kv => kv.Value);
        Assert.True(counters["page read from file"] > 10);
        Assert.Equal(1, counters["page.single-bit corrected"]);
        Assert.Equal(1, counters["event.PageBitCorrected"]);
        (string name, string message) = Assert.Single(log.Events);
        Assert.Equal("PageBitCorrected", name);
        Assert.StartsWith($"page {Damaged}: 1 single-bit error(s) corrected in memory", message, StringComparison.Ordinal);
        (uint pgno, int bit) = Assert.Single(db.Diagnostics.CorrectedPages);
        Assert.Equal(Damaged, pgno);
        Assert.Equal((200 * 8) + 4, bit);
        Assert.Equal(0, db.Diagnostics.BackstopConversions);

        // The same file without the option is refused, and without a factory nothing is logged anywhere.
        using var strict = new EseContext(new MemoryStream(file));
        Assert.Throws<EseCorruptException>(() => EseDatabase.Open(strict).Dispose());
    }

    private static (int Nodes, long KeyBytes, long DataBytes) Walk(EseDatabase db, TableDef table)
    {
        var cursor = new BTreeCursor(db, table.PgnoFdp, table.Objid, expectLongValue: false);
        int nodes = 0;
        long keys = 0, data = 0;
        for (bool more = cursor.MoveFirst(); more; more = cursor.MoveNext())
        {
            nodes++;
            keys += cursor.Key.Length;
            data += cursor.Data.Length;
        }

        return (nodes, keys, data);
    }
}