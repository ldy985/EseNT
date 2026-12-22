using System.Text;
using Microsoft.Isam.Esent.Interop;
using Microsoft.Isam.Esent.Interop.Vista;

namespace EseNT.SampleGenerator;

/// <summary>A table opened for writing. Columns are named; the values are the bytes the engine is given.</summary>
internal sealed class EseTable
{
    /// <summary>JET_coltypUnsignedLongLong and JET_bitColumnCompressed (esent.h), which ManagedEsent does not name.</summary>
    public const JET_coltyp UnsignedLongLong = (JET_coltyp)18;
    public const ColumndefGrbit Compressed = (ColumndefGrbit)0x00080000;

    public const ColumndefGrbit Fixed = ColumndefGrbit.ColumnFixed;
    public const ColumndefGrbit Variable = ColumndefGrbit.None;
    public const ColumndefGrbit Tagged = ColumndefGrbit.ColumnTagged;
    public const ColumndefGrbit MultiValued = ColumndefGrbit.ColumnTagged | ColumndefGrbit.ColumnMultiValued;

    private readonly JET_SESID _session;
    private Dictionary<string, JET_COLUMNID>? _columns;

    private EseTable(JET_SESID session, JET_TABLEID id)
    {
        _session = session;
        Id = id;
    }

    public JET_TABLEID Id { get; }

    /// <summary>Creates a table. The handle locks it: close and open it again before another session uses it.</summary>
    public static EseTable Create(JET_SESID session, JET_DBID database, string name, int pages = 16)
    {
        Api.JetCreateTable(session, database, name, pages, 100, out JET_TABLEID id);
        return new EseTable(session, id);
    }

    public static EseTable Open(JET_SESID session, JET_DBID database, string name, OpenTableGrbit options = OpenTableGrbit.None)
    {
        Api.JetOpenTable(session, database, name, null, 0, options, out JET_TABLEID id);
        return new EseTable(session, id);
    }

    public void Close() => Api.JetCloseTable(_session, Id);

    public EseTable Column(string name, JET_coltyp type, ColumndefGrbit options, int size = 0, JET_CP codePage = JET_CP.None, byte[]? defaultValue = null)
    {
        var definition = new JET_COLUMNDEF { coltyp = type, grbit = options, cbMax = size, cp = codePage };
        Api.JetAddColumn(_session, Id, name, definition, defaultValue, defaultValue?.Length ?? 0, out _);
        _columns = null;
        return this;
    }

    public EseTable Unicode(string name, ColumndefGrbit options, int size = 0, JET_coltyp type = JET_coltyp.Text) => Column(name, type, options, size, JET_CP.Unicode);

    /// <summary>The Id column with the primary index on it.</summary>
    public EseTable PrimaryId(string name = "Id") => Column(name, JET_coltyp.Long, Fixed | ColumndefGrbit.ColumnNotNULL, 4);

    /// <summary>Adds an index; the key is the signed column names, several separated by NUL ("+Small\0-Big").</summary>
    public EseTable Index(string name, string key, CreateIndexGrbit options = CreateIndexGrbit.None)
    {
        key += "\0\0";
        Api.JetCreateIndex(_session, Id, name, options, key, key.Length, 100);
        return this;
    }

    public EseTable PrimaryIndex(string key, string name = "primary") => Index(name, key, CreateIndexGrbit.IndexPrimary);

    public JET_COLUMNID ColumnId(string name) =>
        (_columns ??= new Dictionary<string, JET_COLUMNID>(Api.GetColumnDictionary(_session, Id), StringComparer.Ordinal))[name];

    public void Insert(Action fill) => Update(JET_prep.Insert, fill);

    /// <summary>Inserts a row unless the engine refuses it (a record that is too big, a duplicate key).</summary>
    public bool TryInsert(Action fill)
    {
        Api.JetPrepareUpdate(_session, Id, JET_prep.Insert);
        try
        {
            fill();
            Api.JetUpdate(_session, Id);
            return true;
        }
        catch (EsentErrorException)
        {
            Api.JetPrepareUpdate(_session, Id, JET_prep.Cancel);
            return false;
        }
    }

    /// <summary>Changes the current row.</summary>
    public void Replace(Action fill) => Update(JET_prep.Replace, fill);

    /// <summary>Changes the row with this primary key, which must exist.</summary>
    public void Replace(int id, Action fill)
    {
        Seek(id);
        Replace(fill);
    }

    public bool TrySeek(int id)
    {
        Api.MakeKey(_session, Id, id, MakeKeyGrbit.NewKey);
        return Api.TrySeek(_session, Id, SeekGrbit.SeekEQ);
    }

    public void Seek(int id)
    {
        if (!TrySeek(id))
        {
            throw new InvalidOperationException($"no row {id}");
        }
    }

    public void Delete() => Api.JetDelete(_session, Id);

    public void Delete(int id)
    {
        Seek(id);
        Delete();
    }

    public byte[]? Get(string column) => Api.RetrieveColumn(_session, Id, ColumnId(column));

    /// <summary>Stores a value: null is an explicit NULL (which overrides a default), an empty array a value of no bytes.</summary>
    public void Set(string column, byte[]? value) =>
        Api.JetSetColumn(_session, Id, ColumnId(column), value, value?.Length ?? 0, value is { Length: 0 } ? SetColumnGrbit.ZeroLength : SetColumnGrbit.None, null);

    public void Set(string column, int value) => Set(column, BitConverter.GetBytes(value));

    public void Set(string column, string value) => Set(column, Encoding.Unicode.GetBytes(value));

    /// <summary>Adds a value to a multi-valued column.</summary>
    public void Append(string column, byte[] value) =>
        Api.JetSetColumn(_session, Id, ColumnId(column), value, value.Length, SetColumnGrbit.None, new JET_SETINFO { itagSequence = 0 });

    public void Append(string column, int value) => Append(column, BitConverter.GetBytes(value));

    public void Escrow(string column, int delta) => Api.EscrowUpdate(_session, Id, ColumnId(column), delta);

    public void Escrow(string column, long delta)
    {
        byte[] previous = new byte[sizeof(long)];
        Api.JetEscrowUpdate(_session, Id, ColumnId(column), BitConverter.GetBytes(delta), sizeof(long), previous, previous.Length, out _, EscrowUpdateGrbit.None);
    }

    private void Update(JET_prep kind, Action fill)
    {
        Api.JetPrepareUpdate(_session, Id, kind);
        fill();
        Api.JetUpdate(_session, Id);
    }
}

/// <summary>Transactions of a session.</summary>
internal static class SessionExtensions
{
    public static void Begin(this JET_SESID session) => Api.JetBeginTransaction(session);

    public static void Commit(this JET_SESID session, bool lazy = false) =>
        Api.JetCommitTransaction(session, lazy ? CommitTransactionGrbit.LazyFlush : CommitTransactionGrbit.None);

    /// <summary>Writes the log records of the lazy commits before this to disk.</summary>
    public static void FlushLog(this JET_SESID session) => Api.JetCommitTransaction(session, CommitTransactionGrbit.WaitLastLevel0Commit);

    public static void Rollback(this JET_SESID session) => Api.JetRollback(session, RollbackTransactionGrbit.None);

    public static void Transaction(this JET_SESID session, Action work, bool lazy = false)
    {
        session.Begin();
        work();
        session.Commit(lazy);
    }

    /// <summary>Runs work for each number, committing after every batch.</summary>
    public static void InBatches(this JET_SESID session, IEnumerable<int> numbers, int batch, Action<int> work)
    {
        foreach (int[] chunk in numbers.Chunk(batch))
        {
            session.Transaction(() => Array.ForEach(chunk, work));
        }
    }

    /// <summary>Lets the engine clean up versions, which merges and frees pages in the background.</summary>
    public static void WaitForCleanup(this JET_SESID session)
    {
        for (int i = 0; i < 20; i++)
        {
            Api.JetIdle(session, IdleGrbit.Compact);
            Thread.Sleep(100);
        }
    }
}
