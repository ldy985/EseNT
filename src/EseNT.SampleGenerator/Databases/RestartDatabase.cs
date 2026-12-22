using Microsoft.Isam.Esent.Interop;

namespace EseNT.SampleGenerator.Databases;

/// <summary>
/// The standard database after a clean restart in the middle of its logs, followed by what recovery finds hard: rollbacks
/// (nested too), escrow updates, merges, inserts out of order, long values that grow and shrink, schema changes, and a
/// transaction that is open when the engine is killed.
/// </summary>
internal static class RestartDatabase
{
    /// <summary>Deep enough that the checkpoint never moves: recovery starts at the first log.</summary>
    private const int CheckpointDepth = 512 * 1024 * 1024;

    public static void Dirty(BuildContext context)
    {
        Engine first = context.Start(CheckpointDepth);
        StandardDatabase.Create(first);
        first.Stop();

        Engine engine = context.Start(CheckpointDepth);
        JET_SESID session = engine.Session;
        JET_DBID database = engine.AttachDatabase();
        StandardDatabase tables = StandardDatabase.Open(session, database);
        RollBack(session, tables);
        RollBackNested(session, tables);
        Escrow(session, database);
        Merge(session, tables);
        InsertOutOfOrder(session, tables);
        ChangeLongValues(session, tables.Simple);
        ChangeSchema(session, database, tables.Simple);

        session.Begin();
        InsertBig(tables, 50001, 50100);
        for (int id = 61; id <= 80; id++)
        {
            tables.Rename(id, $"uncommitted-{id}");
        }

        for (int id = 17000; id <= 17018; id += 2)
        {
            tables.Big.Delete(id);
        }

        tables.Empty.Close();
        StandardDatabase.FlushLog(engine);
        Engine.Crash();
    }

    private static void RollBack(JET_SESID session, StandardDatabase tables)
    {
        session.Begin();
        InsertBig(tables, 20001, 20200);
        for (int id = 30; id <= 59; id++)
        {
            tables.Simple.Replace(id, () =>
            {
                tables.Simple.Set("Name", $"rolled-back-{id}");
                tables.Simple.Set("Note", new string('R', 6000 + id));
                tables.Simple.Set("Zip", string.Concat(Enumerable.Repeat("zip-rolled-back-", 450 + (id % 7))));
            });
        }

        DeleteBig(tables, 101, 140);
        session.Rollback();
    }

    /// <summary>An inner transaction rolled back in one that commits, and one committed into an outer that is rolled back.</summary>
    private static void RollBackNested(JET_SESID session, StandardDatabase tables)
    {
        session.Begin();
        InsertBig(tables, 20201, 20250);
        session.Begin();
        for (int id = 60; id <= 79; id++)
        {
            tables.Rename(id, $"level2-{id}");
        }

        DeleteBig(tables, 141, 150);
        session.Rollback();
        InsertBig(tables, 20251, 20255);
        session.Commit();

        session.Begin();
        InsertBig(tables, 20276, 20280);
        session.Transaction(() => InsertBig(tables, 20256, 20275));
        session.Rollback();
    }

    private static void Escrow(JET_SESID session, JET_DBID database)
    {
        EseTable table = EseTable.Create(session, database, "Esc")
            .PrimaryId()
            .Column("Bal", JET_coltyp.Long, EseTable.Fixed | ColumndefGrbit.ColumnEscrowUpdate, 4, defaultValue: BitConverter.GetBytes(0))
            .PrimaryIndex("+Id");
        int[] ids = [.. Enumerable.Range(1, 20)];
        session.InBatches(ids, ids.Length, id => table.Insert(() =>
        {
            table.Set("Id", id);
            table.Set("Bal", 100);
        }));
        session.InBatches(ids, ids.Length, AddThree);
        session.Begin();
        Array.ForEach(ids, AddThree);
        session.Rollback();

        void AddThree(int id)
        {
            table.Seek(id);
            table.Escrow("Bal", 3);
        }
    }

    /// <summary>Deletes 15000 of the 20000 rows of Big, as ranges and as every other row, and every row of Wide.</summary>
    private static void Merge(JET_SESID session, StandardDatabase tables)
    {
        DeleteWhere(1, 500, _ => true);
        DeleteWhere(1001, 6000, _ => true);
        DeleteWhere(6002, 10000, id => id % 2 == 0);
        DeleteWhere(10001, 15000, _ => true);
        DeleteWhere(15001, 20000, id => id % 2 == 1);
        session.WaitForCleanup();
        session.Transaction(() =>
        {
            for (int id = 1; id <= 50; id++)
            {
                tables.Wide.Delete(id);
            }
        });

        void DeleteWhere(int first, int last, Func<int, bool> condition) =>
            session.InBatches(Enumerable.Range(first, last - first + 1).Where(condition), int.MaxValue, tables.Big.Delete);
    }

    /// <summary>1000 rows in descending order, then 2000 in a permuted one.</summary>
    private static void InsertOutOfOrder(JET_SESID session, StandardDatabase tables) =>
        session.InBatches(Enumerable.Range(0, 3000).Select(k => k < 1000 ? 43000 - k : 40001 + ((k - 1000) * 1237 % 2000)), 500, tables.InsertBig);

    /// <summary>Doubles, halves or changes four bytes in the middle of up to 300 binary values.</summary>
    private static void ChangeLongValues(JET_SESID session, EseTable simple) => session.Transaction(() =>
    {
        int changed = 0;
        for (int id = 1; id <= 500 && changed < 300; id++)
        {
            if (!simple.TrySeek(id) || simple.Get("Blob") is not { Length: >= 16 } value)
            {
                continue;
            }

            changed++;
            int middle = value.Length / 2;
            simple.Replace(() => simple.Set("Blob", changed % 7 == 0
                ? [.. value, .. Enumerable.Range(value.Length, value.Length).Select(j => (byte)((j ^ id) & 0xFF))]
                : changed % 5 == 0 ? value[..middle] : [.. value[..middle], 0xDE, 0xDF, 0xE0, 0xE1, .. value[(middle + 4)..]]));
        }
    });

    /// <summary>A new table with an index, a new column on a table with rows, and a table that is created and deleted.</summary>
    private static void ChangeSchema(JET_SESID session, JET_DBID database, EseTable simple)
    {
        EseTable late = EseTable.Create(session, database, "Late").PrimaryId().Unicode("Txt", EseTable.Variable, 60).PrimaryIndex("+Id").Index("ixTxt", "+Txt");
        session.InBatches(Enumerable.Range(1, 500), 100, id => late.Insert(() =>
        {
            late.Set("Id", id);
            late.Set("Txt", $"late-{id}");
        }));
        late.Close();

        simple.Column("Extra", JET_coltyp.Long, EseTable.Tagged, 4);
        session.InBatches(Enumerable.Range(1, 10), 10, id => simple.Replace(id, () => simple.Set("Extra", id * 10)));

        EseTable temporary = EseTable.Create(session, database, "Temp1").PrimaryId().Unicode("Name", EseTable.Variable, 40).PrimaryIndex("+Id");
        session.InBatches(Enumerable.Range(1, 50), 50, id => temporary.Insert(() =>
        {
            temporary.Set("Id", id);
            temporary.Set("Name", $"temp-{id}");
        }));
        temporary.Close();
        Api.JetDeleteTable(session, database, "Temp1");
    }

    private static void InsertBig(StandardDatabase tables, int first, int last)
    {
        for (int id = first; id <= last; id++)
        {
            tables.InsertBig(id);
        }
    }

    private static void DeleteBig(StandardDatabase tables, int first, int last)
    {
        for (int id = first; id <= last; id++)
        {
            tables.Big.Delete(id);
        }
    }
}
