using Microsoft.Isam.Esent.Interop;

namespace EseNT.SampleGenerator.Databases;

/// <summary>Tagged areas of more than 8191 bytes (possible from 16 KiB pages on), and rows deleted while a reader still sees them.</summary>
internal static class TaggedAreaDatabase
{
    /// <summary>
    /// Killed, because the engine refuses to shut down while a session has a transaction open. The deleted rows of Del are
    /// then flag-deleted nodes.
    /// </summary>
    public static void Dirty(BuildContext context)
    {
        Engine engine = context.Start();
        JET_SESID session = engine.Session;
        JET_DBID database = engine.CreateDatabase();
        LargeTaggedAreas(session, database);

        EseTable table = EseTable.Create(session, database, "Del").PrimaryId().Column("Pay", JET_coltyp.Binary, EseTable.Variable, 100).PrimaryIndex("+Id");
        session.InBatches(Enumerable.Range(1, 5000), 500, i => table.Insert(() =>
        {
            table.Set("Id", i);
            table.Set("Pay", EdgeDatabase.Pattern(i, 100, 3));
        }));
        table.Close();

        JET_SESID reader = engine.BeginSession();
        EseTable seen = EseTable.Open(reader, engine.OpenDatabase(reader), "Del");
        reader.Begin();
        seen.Seek(1);
        seen.Get("Pay");

        table = EseTable.Open(session, database, "Del");
        session.InBatches(Enumerable.Range(1000, 3000), 3000, table.Delete);
        Engine.Crash();
    }

    private static void LargeTaggedAreas(JET_SESID session, JET_DBID database)
    {
        EseTable table = EseTable.Create(session, database, "BigTag").PrimaryId();
        for (int j = 0; j < 150; j++)
        {
            table.Column($"B{j:000}", JET_coltyp.Binary, EseTable.Tagged, 255);
        }

        for (int k = 0; k < 20; k++)
        {
            table.Column($"M{k:00}", JET_coltyp.Binary, EseTable.MultiValued, 255);
        }

        for (int k = 0; k < 5; k++)
        {
            table.Column($"G{k:00}", JET_coltyp.Long, EseTable.Tagged, 4);
        }

        table.PrimaryIndex("+Id");
        session.InBatches(Enumerable.Range(21, 5), 1, i => table.Insert(() =>
        {
            table.Set("Id", i);
            for (int k = 0; k < 3; k++)
            {
                table.Set($"B{k:000}", EdgeDatabase.Pattern(i + k, 10 + ((i - 20) * 3), 5));
                table.Append($"M{k:00}", EdgeDatabase.Pattern(i + k, 20, 3));
            }

            table.Set("G00", i);
        }));

        // One column has 40 values of up to 255 bytes: more than 8191 bytes in one tagged column.
        int[] counts = [2, 3, 40, .. Enumerable.Range(3, 17).Select(k => k % 3)];
        session.InBatches(Enumerable.Range(1, 20), 1, i => EdgeDatabase.InsertLargest(table, 150, count =>
        {
            table.Set("Id", i);
            for (int j = 0; j < count; j++)
            {
                table.Set($"B{j:000}", (i + j) % 7 == 0 ? null : EdgeDatabase.Pattern((i * 3) + j, 200 + (((i * 13) + (j * 7)) % 56), 7));
            }

            for (int k = 0; k < counts.Length; k++)
            {
                for (int v = 0; v < counts[k]; v++)
                {
                    table.Append($"M{k:00}", EdgeDatabase.Pattern((i * 31) + (k * 7) + v, 200 + (v * 11 % 56), 5));
                }
            }

            for (int k = 0; k < 3; k++)
            {
                table.Set($"G{k:00}", (i * 10) + k);
            }

            if (i % 2 == 0)
            {
                table.Set("G03", i);
            }

            table.Set("G04", i % 3 == 0 ? null : BitConverter.GetBytes(-i));
        }));
    }
}
