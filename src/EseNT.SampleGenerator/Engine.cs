using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Isam.Esent.Interop;

namespace EseNT.SampleGenerator;

/// <summary>One running instance of esent.dll on a folder, with one session. The page size is a setting of the whole process.</summary>
internal sealed class Engine
{
    /// <summary>The database file every case makes.</summary>
    public const string DatabaseFile = "test.edb";

    /// <summary>JET_paramBaseName: the prefix of the log files.</summary>
    public const string LogBaseName = "tst";

    private const JET_param EngineFormatVersion = (JET_param)194;   // JET_paramEngineFormatVersion (jethdr.w)
    private const int LogFileKilobytes = 1024;

    private readonly JET_INSTANCE _instance;

    private Engine(string folder, JET_INSTANCE instance)
    {
        Folder = folder;
        _instance = instance;
        Session = BeginSession();
    }

    public string Folder { get; }

    public JET_SESID Session { get; }

    /// <summary>The database created last.</summary>
    public JET_DBID LastDatabase { get; private set; }

    /// <summary>Starts the engine; with recovery on, this replays the logs in the folder.</summary>
    /// <param name="folder">The folder of the logs and the checkpoint.</param>
    /// <param name="pageSize">The page size in bytes.</param>
    /// <param name="formatVersion">The engine format version to create databases with; 0 for the newest.</param>
    /// <param name="checkpointDepth">How many bytes of log the checkpoint may lag; 0 for the default.</param>
    /// <param name="recovery">False to run without logs.</param>
    public static Engine Start(string folder, int pageSize, int formatVersion = 0, int checkpointDepth = 0, bool recovery = true)
    {
        if (formatVersion != 0)
        {
            Set(JET_INSTANCE.Nil, EngineFormatVersion, formatVersion);
        }

        Set(JET_INSTANCE.Nil, JET_param.DatabasePageSize, pageSize);
        Api.JetCreateInstance(out JET_INSTANCE instance, "generator");
        Set(instance, JET_param.CircularLog, 0);
        Set(instance, JET_param.LogFileSize, LogFileKilobytes);
        Set(instance, JET_param.BaseName, LogBaseName);
        Set(instance, JET_param.SystemPath, folder + "\\");
        Set(instance, JET_param.LogFilePath, folder + "\\");
        Set(instance, JET_param.TempPath, Path.Combine(folder, "temp.jet"));
        Set(instance, JET_param.CreatePathIfNotExist, 1);
        if (checkpointDepth != 0)
        {
            Set(instance, JET_param.CheckpointDepthMax, checkpointDepth);
        }

        if (!recovery)
        {
            Set(instance, JET_param.Recovery, "off");
        }

        Api.JetInit(ref instance);
        return new Engine(folder, instance);
    }

    public JET_SESID BeginSession()
    {
        Api.JetBeginSession(_instance, out JET_SESID session, null, null);
        return session;
    }

    public JET_DBID CreateDatabase(string file = DatabaseFile)
    {
        Api.JetCreateDatabase(Session, Path.Combine(Folder, file), null, out JET_DBID database, CreateDatabaseGrbit.None);
        LastDatabase = database;
        return database;
    }

    /// <summary>Attaches an existing database of the folder and opens it.</summary>
    public JET_DBID AttachDatabase()
    {
        Api.JetAttachDatabase(Session, Path.Combine(Folder, DatabaseFile), AttachDatabaseGrbit.None);
        return OpenDatabase(Session);
    }

    /// <summary>Opens the attached database in another session: database ids belong to a session.</summary>
    public JET_DBID OpenDatabase(JET_SESID session)
    {
        Api.JetOpenDatabase(session, Path.Combine(Folder, DatabaseFile), null, out JET_DBID database, OpenDatabaseGrbit.None);
        return database;
    }

    /// <summary>A clean shutdown. Ending the session closes its tables and databases.</summary>
    public void Stop()
    {
        Api.JetEndSession(Session, EndSessionGrbit.None);
        Api.JetTerm(_instance);
    }

    /// <summary>Ends the process without a shutdown, which leaves the databases dirty.</summary>
    [DoesNotReturn]
    public static void Crash()
    {
        Process.GetCurrentProcess().Kill();
        throw new UnreachableException();
    }

    /// <summary>
    /// Commits a row on a second session. The commit is durable, so it also flushes the log records of the transaction
    /// that the first session has open.
    /// </summary>
    public void FlushLogWithRow(string table, Action<EseTable> fill)
    {
        JET_SESID session = BeginSession();
        EseTable target = EseTable.Open(session, OpenDatabase(session), table);
        session.Transaction(() => target.Insert(() => fill(target)));
    }

    private static void Set(JET_INSTANCE instance, JET_param parameter, int value) =>
        Api.JetSetSystemParameter(instance, JET_SESID.Nil, parameter, new IntPtr(value), null);

    private static void Set(JET_INSTANCE instance, JET_param parameter, string value) =>
        Api.JetSetSystemParameter(instance, JET_SESID.Nil, parameter, IntPtr.Zero, value);
}
