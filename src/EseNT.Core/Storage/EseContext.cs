using EseNT.Core.Diagnostics.Internal;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using EseNT.Core.Headers;
using EseNT.Core.Redo.Internal;
using EseNT.Core.Sorting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace EseNT.Core.Storage;

/// <summary>
/// Everything needed to read one database: the database file and, for a database that was not shut down cleanly, its
/// checkpoint file and transaction log files. Build one from streams, or let <see cref="FromDatabasePath"/> collect the
/// files that sit next to a database on disk. Pass it to <see cref="EseDatabase.Open(EseContext, EseOpenOptions?)"/>.
/// <para>
/// Log files are identified by the generation number in their header, never by their name. Names matter in one way only:
/// as in the engine, a log set is the files that share a base name ("edb" for edb.log, edb0001A.log, edb.chk). Parts
/// without a name all belong to one unnamed set, so a context built from bare streams should hold one log set.
/// </para>
/// </summary>
public sealed class EseContext : IDisposable
{
    private readonly bool _leaveOpen;

    /// <summary>Creates a context for <paramref name="database"/>.</summary>
    /// <param name="database">The database file.</param>
    /// <param name="leaveOpen">When false (default) disposing the context disposes every part in it.</param>
    public EseContext(EseFile database, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(database);
        Database = database;
        _leaveOpen = leaveOpen;
    }

    /// <summary>Creates a context for a database stream.</summary>
    public EseContext(Stream database, string? name = null, bool leaveOpen = false)
        : this(EseFile.FromStream(database, name, leaveOpen))
    {
    }

    /// <summary>The database file.</summary>
    public EseFile Database { get; }

    /// <summary>Candidate checkpoint files (normally none or one). Ones of another log set or with a bad checksum are ignored.</summary>
    public IList<EseFile> Checkpoints { get; } = [];

    /// <summary>Transaction log files in any order. Files of another log set or with an invalid header are ignored.</summary>
    public IList<EseFile> Logs { get; } = [];

    /// <summary>
    /// The Windows sorting weight table (SortDefault.nls), needed only to build keys of Unicode text index segments
    /// (<see cref="EseDatabase.MakeKey"/>); null when not supplied.
    /// </summary>
    public NlsSortTable? SortTable { get; set; }

    /// <summary>Adds the sorting weight table from a stream (read to its end) and returns the context.</summary>
    public EseContext AddSortTable(Stream stream)
    {
        SortTable = NlsSortTable.FromStream(stream);
        return this;
    }

    /// <summary>Where the checkpoint and log parts came from (a directory, an archive name), for messages only.</summary>
    public string Location { get; init; } = "the context";

    /// <summary>Adds a checkpoint stream and returns the context.</summary>
    public EseContext AddCheckpoint(Stream stream, string? name = null, bool leaveOpen = false)
    {
        Checkpoints.Add(EseFile.FromStream(stream, name, leaveOpen));
        return this;
    }

    /// <summary>Adds a transaction log stream and returns the context.</summary>
    public EseContext AddLog(Stream stream, string? name = null, bool leaveOpen = false)
    {
        Logs.Add(EseFile.FromStream(stream, name, leaveOpen));
        return this;
    }

    /// <summary>
    /// Builds a context from files on disk: the database at <paramref name="databasePath"/>, plus every <c>*.chk</c> and
    /// <c>*.log</c> file of <paramref name="logDirectory"/> (default: the database's directory). The database handle is held
    /// open; checkpoint and log files are opened only while they are read.
    /// </summary>
    /// <exception cref="EseCorruptException">The database file cannot be opened.</exception>
    public static EseContext FromDatabasePath(string databasePath, string? logDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(databasePath);
        EseFile database = EseFile.FromPath(databasePath);
        try
        {
            string dir = logDirectory ?? Path.GetDirectoryName(Path.GetFullPath(databasePath))!;
            var context = new EseContext(database) { Location = dir };
            try
            {
                foreach (string chk in CheckpointFilesIn(dir))
                {
                    context.Checkpoints.Add(EseFile.FromPath(chk, keepOpen: false));
                }

                foreach (string log in LogFilesIn(dir))
                {
                    context.Logs.Add(EseFile.FromPath(log, keepOpen: false));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The directory cannot be listed. A clean database needs nothing from it; a dirty one then fails with
                // "no usable checkpoint file and no log files", which names the location.
                context.Checkpoints.Clear();
                context.Logs.Clear();
            }

            return context;
        }
        catch
        {
            database.Dispose();
            throw;
        }
    }

    /// <summary>Checkpoint files of a directory: <c>*.chk</c>, then <c>*.jcp</c> (non-legacy file names).</summary>
    internal static IEnumerable<string> CheckpointFilesIn(string dir) =>
        Directory.Exists(dir) ? [.. Directory.GetFiles(dir, "*.chk"), .. Directory.GetFiles(dir, "*.jcp")] : [];

    /// <summary>Log files of a directory: <c>*.log</c>, then <c>*.jtx</c> (non-legacy file names).</summary>
    internal static IEnumerable<string> LogFilesIn(string dir) =>
        Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*.log").Concat(Directory.EnumerateFiles(dir, "*.jtx")) : [];

    /// <summary>
    /// Basic validation without reading any table data: parses the database header, and for a dirty database works out
    /// which checkpoint and log files belong to it and whether every required generation is present. Nothing is replayed.
    /// </summary>
    public EseContextReport Validate() => Validate(NullLoggerFactory.Instance);

    /// <summary><see cref="Validate()"/>, logging which checkpoint and log files are used or skipped to <paramref name="loggerFactory"/>.</summary>
    public EseContextReport Validate(ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(loggerFactory);
        var problems = new List<string>();
        DatabaseHeader? header = null;
        try
        {
            header = DatabaseHeader.Read(Database, allowDirty: true);
        }
        catch (Exception ex) when (ex is EseException || EseGuard.IsBackstop(ex))
        {
            problems.Add(ex is EseException ? ex.Message : EseGuard.Convert(null, ex).Message);
            return new EseContextReport(null, false, null, [], [], problems);
        }

        if (header.DbState != JetDbState.DirtyShutdown)
        {
            return new EseContextReport(header, false, null, [], [], problems);
        }

        Log.LgPos? start = null;
        int[] present = [];
        var missing = new List<int>();
        try
        {
            var resolved = ReplaySource.Resolve(this, header, loggerFactory);
            start = resolved.Start;
            present = [.. resolved.Log.Generations.Keys];
            for (int gen = resolved.Start.Gen; gen <= header.LGenMaxRequired; gen++)
            {
                if (!resolved.Log.Generations.ContainsKey(gen))
                {
                    missing.Add(gen);
                }
            }

            if (missing.Count > 0)
            {
                problems.Add($"required log generation(s) missing: {string.Join(", ", missing)}");
            }
        }
        catch (Exception ex) when (ex is EseException || EseGuard.IsBackstop(ex))
        {
            problems.Add(ex is EseException ? ex.Message : EseGuard.Convert(null, ex).Message);
        }

        return new EseContextReport(header, true, start, present, missing, problems);
    }

    /// <summary>Disposes every part unless the context was created with leaveOpen.</summary>
    public void Dispose()
    {
        if (_leaveOpen)
        {
            return;
        }

        Database.Dispose();
        foreach (EseFile part in Checkpoints)
        {
            part.Dispose();
        }

        foreach (EseFile part in Logs)
        {
            part.Dispose();
        }
    }
}