using Microsoft.Isam.Esent.Interop;
using Microsoft.Isam.Esent.Interop.Vista;

namespace EseNT.SampleGenerator.Databases;

/// <summary>
/// Databases killed after a workload, for the replay of logs. Table T has a unique and two other indexes, two escrow columns
/// and long values. Its first rows are written and shut down cleanly; the workload then runs in a second instance whose
/// checkpoint does not move, so that its whole log is replayed. The seed fixes the rows and the operations.
/// </summary>
internal sealed class ReplayDatabase
{
    private const int CheckpointDepth = 512 * 1024 * 1024;

    private readonly Engine _engine;
    private readonly JET_DBID _database;
    private readonly EseTable _table;
    private readonly Random _random;

    private ReplayDatabase(BuildContext context, int seed, int rows, Func<Random, int?> longValueSize)
    {
        _random = new Random(seed);
        Engine first = context.Start(CheckpointDepth);
        EseTable table = CreateTable(first.Session, first.CreateDatabase(), "T");
        for (int id = 1; id <= rows; id++)
        {
            first.Session.Transaction(() => Insert(table, id, longValueSize(_random)), lazy: true);
        }

        first.Stop();
        _engine = context.Start(CheckpointDepth);
        _database = _engine.AttachDatabase();
        _table = EseTable.Open(Session, _database, "T");
        BaseRows = rows;
    }

    private JET_SESID Session => _engine.Session;

    private int BaseRows { get; }

    /// <summary>A table created in the replayed logs; its rows fill several pages when <paramref name="rows"/> is large.</summary>
    public static Action<BuildContext> NewTable(int seed, int rows, int padding) => context =>
    {
        var run = new ReplayDatabase(context, seed, 200, _ => null);
        JET_SESID session = run.Session;
        session.Begin();
        EseTable table = EseTable.Create(session, run._database, "N1", 1).Column("A", JET_coltyp.Long, EseTable.Fixed).Unicode("B", EseTable.Variable).PrimaryIndex("+A");
        session.Commit();
        session.InBatches(Enumerable.Range(1, rows), 1, i => table.Insert(() =>
        {
            table.Set("A", i);
            table.Set("B", $"row{i}{new string('x', padding)}");
        }));
        Engine.Crash();
    };

    /// <summary>T deleted; with <paramref name="rows"/>, a new table is then written over the pages that were freed.</summary>
    public static Action<BuildContext> DeletedTable(int seed, int rows) => context =>
    {
        var run = new ReplayDatabase(context, seed, 3000, _ => 600);
        JET_SESID session = run.Session;
        run._table.Close();
        session.Transaction(() => Api.JetDeleteTable(session, run._database, "T"));
        if (rows > 0)
        {
            session.WaitForCleanup();
            EseTable table = CreateTable(session, run._database, "T2");
            session.InBatches(Enumerable.Range(1, rows), 1, id => run.Insert(table, id, 600));
        }

        Engine.Crash();
    };

    /// <summary>
    /// Rows deleted in a random order, a percentage of the remaining ones per wave. Between the waves the engine removes the
    /// deleted nodes, which merges pages.
    /// </summary>
    public static Action<BuildContext> Merges(int seed, params int[] percentages) => context =>
    {
        var run = new ReplayDatabase(context, seed, 3000, random => random.Next(40, 1100));
        JET_SESID session = run.Session;
        int[] ids = [.. Enumerable.Range(1, run.BaseRows).OrderBy(_ => run._random.Next())];
        int remaining = ids.Length;
        for (int wave = 0; wave < percentages.Length; wave++)
        {
            if (wave > 0)
            {
                session.WaitForCleanup();
            }

            for (int count = remaining * percentages[wave] / 100; count > 0; count--)
            {
                int id = ids[--remaining];
                session.Transaction(() => run._table.Delete(id), lazy: true);
            }
        }

        session.FlushLog();
        Engine.Crash();
    };

    /// <summary>Every row deleted, and the engine left to remove the nodes: each tree shrinks to its root (EmptyTree records).</summary>
    public static Action<BuildContext> EmptiedTrees(int seed) => context =>
    {
        var run = new ReplayDatabase(context, seed, 1000, _ => 0);
        run.Session.InBatches(Enumerable.Range(1, run.BaseRows), 100, run._table.Delete);
        run.Session.WaitForCleanup();

        // The cleanup of a page can lose against that of its neighbour, which leaves a last empty leaf; every new delete tries again.
        for (int id = run.BaseRows + 1; id <= run.BaseRows + 4; id++)
        {
            run.Session.Transaction(() => run.Insert(run._table, id, 0));
            run.Session.Transaction(() => run._table.Delete(id));
            run.Session.WaitForCleanup();
        }

        run.Session.FlushLog();
        Engine.Crash();
    };

    /// <summary>Rows deleted and inserted again with the same key: 100 committed, 40 in a transaction left open.</summary>
    public static Action<BuildContext> InsertOverDeleted(int seed) => context =>
    {
        var run = new ReplayDatabase(context, seed, 200, _ => null);
        for (int id = 1; id <= 100; id++)
        {
            run.Session.Transaction(() => run.DeleteAndInsert(id), lazy: true);
        }

        run.Session.Begin();
        for (int id = 101; id <= 140; id++)
        {
            run.DeleteAndInsert(id);
        }

        run.FlushLogAndCrash(8888888);
    };

    /// <summary>800 to 3000 random inserts, changes, deletes and escrow updates in transactions nested up to four deep.</summary>
    public static Action<BuildContext> RandomOperations(int seed) => context =>
    {
        var run = new ReplayDatabase(context, seed, 300, _ => null);
        run.RunRandomOperations();
        run.FlushLogAndCrash(9999999);
    };

    /// <summary>Two databases in one log, with a transaction open that spans both.</summary>
    public static Action<BuildContext> TwoDatabases(int seed) => context =>
    {
        var run = new ReplayDatabase(context, seed, 200, _ => null);
        EseTable other = CreateTable(run.Session, run._engine.CreateDatabase(BuildContext.SecondDatabaseFile), "U");
        other = EseTable.Open(run.Session, run._engine.LastDatabase, "U");
        for (int i = 1; i <= 150; i++)
        {
            run.Session.Transaction(() =>
            {
                if (i <= 40 && run._table.TrySeek(i))
                {
                    run._table.Delete();
                }

                run.Insert(run._table, 1000 + i);
                run.Insert(other, i, i % 7 == 0 ? 900 : null);
            }, lazy: true);
        }

        run.Session.Begin();
        for (int i = 151; i <= 190; i++)
        {
            run.Insert(run._table, 1000 + i);
            run.Insert(other, i);
        }

        run.FlushLogAndCrash(7777777);
    };

    private static EseTable CreateTable(JET_SESID session, JET_DBID database, string name)
    {
        session.Begin();
        EseTable table = EseTable.Create(session, database, name, 1)
            .Column("Id", JET_coltyp.Long, EseTable.Fixed | ColumndefGrbit.ColumnNotNULL)
            .Column("Grp", JET_coltyp.Long, EseTable.Fixed)
            .Column("Cnt", JET_coltyp.Long, EseTable.Fixed | ColumndefGrbit.ColumnEscrowUpdate | ColumndefGrbit.ColumnNotNULL, defaultValue: new byte[4])
            .Column("Big", VistaColtyp.LongLong, EseTable.Fixed | ColumndefGrbit.ColumnEscrowUpdate | ColumndefGrbit.ColumnNotNULL, defaultValue: new byte[8])
            .Unicode("Txt", EseTable.Variable, 255)
            .Column("Lv", JET_coltyp.LongBinary, EseTable.Tagged)
            .PrimaryIndex("+Id")
            .Index("ixGrp", "+Grp")
            .Index("ixTxt", "+Txt");
        session.Commit(lazy: true);
        table.Close();
        return EseTable.Open(session, database, name);
    }

    /// <summary>Inserts a row; without a size, a fifth of the rows get a long value of a random size.</summary>
    private void Insert(EseTable table, int id, int? longValueSize = null) => table.Insert(() =>
    {
        table.Set("Id", id);
        table.Set("Grp", _random.Next(50));
        int padding = _random.Next(0, 60);
        table.Set("Txt", $"k{id % 97:D3}{new string((char)('a' + _random.Next(26)), padding)}");
        int size = longValueSize ?? _random.Next(10) switch { 0 => _random.Next(1, 3000), 1 => _random.Next(5000, 20000), _ => 0 };
        if (size > 0)
        {
            table.Set("Lv", RandomBytes(size));
        }
    });

    private void DeleteAndInsert(int id)
    {
        _table.Delete(id);
        Insert(_table, id);
    }

    private void RunRandomOperations()
    {
        int operations = _random.Next(800, 3000), depth = 0, next = BaseRows + 1;
        for (int i = 0; i < operations; i++)
        {
            if (depth == 0 || _random.Next(8) == 0)
            {
                Session.Begin();
                depth++;
            }

            int id = _random.Next(1, next + 50);
            switch (_random.Next(10))
            {
                case <= 2 when !_table.TrySeek(id):
                    Insert(_table, next++);
                    break;
                case 3 or 4 when _table.TrySeek(id):
                    _table.Replace(ChangeRandomColumns);
                    break;
                case 5 or 6 when _table.TrySeek(id):
                    _table.Delete();
                    break;
                case 7 when _table.TrySeek(id):
                    _table.Escrow("Cnt", _random.Next(-5, 9));
                    _table.Escrow("Big", (long)_random.Next(-5, 9));
                    break;
                case 8 when _random.Next(3) == 0:
                    if (_random.Next(2) == 0)
                    {
                        Session.Rollback();
                    }
                    else
                    {
                        Session.Commit(lazy: true);
                    }

                    depth--;
                    break;
                case 9:
                    _random.Next(40);   // was a call to JetIdle between transactions; drawn so that a seed keeps its operations
                    break;
            }

            if (depth > 4)
            {
                Session.Commit(lazy: true);
                depth--;
            }
        }
    }

    private void ChangeRandomColumns()
    {
        _table.Set("Grp", _random.Next(50));
        if (_random.Next(2) == 0)
        {
            _table.Set("Txt", $"z{new string('q', _random.Next(0, 80))}");
        }

        if (_random.Next(6) == 0)
        {
            byte[] value = RandomBytes(_random.Next(0, 9000));
            _table.Set("Lv", value.Length == 0 ? null : value);
        }
    }

    private void FlushLogAndCrash(int id)
    {
        _engine.FlushLogWithRow("T", table => table.Set("Id", id));
        Engine.Crash();
    }

    private byte[] RandomBytes(int length)
    {
        byte[] bytes = new byte[length];
        _random.NextBytes(bytes);
        return bytes;
    }
}
