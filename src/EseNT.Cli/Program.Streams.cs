using System.Globalization;
using System.Text;
using System.Text.Json;
using EseNT.Core;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using EseNT.Core.Log;
using EseNT.Core.Pages;
using EseNT.Core.Records;
using EseNT.Core.Redo;
using EseNT.Core.Schema;
using EseNT.Core.Storage;
using Microsoft.Extensions.Logging;

namespace EseNT.Cli;

internal static partial class Program
{
    /// <summary>How the parts of a hand-built context are named (the library must cope with each).</summary>
    internal enum StreamNames
    {
        FileName,
        None,
        FullPath,
        CheckpointOnly,
    }

    internal static StreamNames _streamNames = StreamNames.FileName;

    internal static string? PartName(string path, bool isCheckpoint) => _streamNames switch
    {
        StreamNames.None => null,
        StreamNames.FullPath => path,
        StreamNames.CheckpointOnly => isCheckpoint ? Path.GetFileName(path) : null,
        _ => Path.GetFileName(path),
    };

    /// <summary>
    /// validate &lt;edb&gt; [log file name to leave out]: builds a context over short-read streams and prints
    /// <see cref="EseContext.Validate"/>. With "tiny" as the path the database is a 10-byte stream.
    /// </summary>
    internal static int ValidateContext(string path, string? leaveOut)
    {
        using var context = path == "tiny"
            ? new EseContext(new MemoryStream(new byte[10]), "tiny.edb")
            : new EseContext(OpenShort(path), Path.GetFileName(path));
        if (path != "tiny")
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
            foreach (string chk in Directory.GetFiles(dir, "*.chk"))
            {
                context.AddCheckpoint(OpenShort(chk), Path.GetFileName(chk));
            }

            foreach (string log in Directory.EnumerateFiles(dir, "*.log"))
            {
                if (!string.Equals(Path.GetFileName(log), leaveOut, StringComparison.OrdinalIgnoreCase))
                {
                    context.AddLog(OpenShort(log), Path.GetFileName(log));
                }
            }
        }

        EseContextReport r = context.Validate();
        Console.WriteLine($"valid {r.IsValid}, header {(r.Header is null ? "none" : $"{r.Header.DbState} page {r.Header.PageSize}")}, needs replay {r.NeedsReplay}, start {r.ReplayStart?.ToString() ?? "-"}");
        Console.WriteLine($"  log generations: {(r.LogGenerations.Count == 0 ? "-" : $"{r.LogGenerations[0]}..{r.LogGenerations[^1]} ({r.LogGenerations.Count})")}, missing: {(r.MissingGenerations.Count == 0 ? "-" : string.Join(",", r.MissingGenerations))}");
        foreach (string p in r.Problems)
        {
            Console.WriteLine($"  problem: {p}");
        }

        return r.IsValid ? 0 : 1;
    }

    /// <summary>A read-only stream over a file that never returns more than 1000 bytes per read.</summary>
    internal sealed class ShortReadStream(FileStream inner) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length => inner.Length;

        public override long Position { get => inner.Position; set => inner.Position = value; }

        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, Math.Min(count, 1000));

        public override int Read(Span<byte> buffer) => inner.Read(buffer[..Math.Min(buffer.Length, 1000)]);

        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);

        public override void Flush()
        {
        }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    internal static ShortReadStream OpenShort(string path) =>
        new ShortReadStream(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));

    internal static EseDatabase OpenViaStreams(Mode mode, string path, out ReplayStats? stats, EseOpenOptions? options)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Stream dbStream;
        try
        {
            dbStream = OpenShort(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new EseCorruptException($"cannot open {path}: {ex.Message}", ex);
        }

        var context = new EseContext(dbStream, PartName(path, false)) { Location = dir };
        try
        {
            foreach (string chk in Directory.GetFiles(dir, "*.chk"))
            {
                context.AddCheckpoint(OpenShort(chk), PartName(chk, true));
            }

            foreach (string log in Directory.EnumerateFiles(dir, "*.log"))
            {
                context.AddLog(OpenShort(log), PartName(log, false));
            }

            var recovery = mode switch
            {
                Mode.Clean => EseRecoveryMode.RequireClean,
                Mode.Raw => EseRecoveryMode.None,
                Mode.NoUndo => EseRecoveryMode.RedoOnly,
                _ => EseRecoveryMode.Replay,
            };
            var (db, st) = EseDatabase.OpenWithReplay(context, (options ?? EseOpenOptions.Default) with { Recovery = recovery });
            stats = mode is Mode.Clean or Mode.Raw ? null : st;
            _streamContexts.Add(db, context);
            return db;
        }
        catch
        {
            context.Dispose();
            throw;
        }
    }

    /// <summary>Keeps each hand-built context alive as long as its database (the tool never disposes them explicitly).</summary>
    internal static readonly System.Runtime.CompilerServices.ConditionalWeakTable<EseDatabase, EseContext> _streamContexts = new();

    internal static EseDatabase OpenFor(Mode mode, string path, out ReplayStats? stats, EseOpenOptions? options = null)
    {
        stats = null;
        if (_useStreams)
        {
            return OpenViaStreams(mode, path, out stats, options);
        }

        switch (mode)
        {
            case Mode.Clean:
                return EseDatabase.OpenClean(path, options);
            case Mode.Raw:
                return EseDatabase.OpenRaw(path, options);
            case Mode.NoUndo:
            {
                var o = EseDatabase.OpenWithReplay(path, undo: false, options);
                stats = o.Stats;
                return o.Db;
            }

            default:
            {
                var o = EseDatabase.OpenWithReplay(path, true, options);
                stats = o.Stats;
                return o.Db;
            }
        }
    }

    internal static DumpResult DumpCore(string edbPath, string outPath, Mode mode, bool verbose, EseOpenOptions? options = null)
    {
        var log = new CounterLog();
        options = (options ?? EseOpenOptions.Default) with { LoggerFactory = log };
        try
        {
            using var db = OpenFor(mode, edbPath, out var stats, options);
            bool dirty = db.Header.DbState == JetDbState.DirtyShutdown;
            string state = !dirty ? "clean" : mode switch
            {
                Mode.Raw => "dirty-raw",
                Mode.NoUndo => "dirty-noundo",
                _ => "dirty-replayed",
            };
            if (dirty && stats is not null)
            {
                using (var rw = new StreamWriter(outPath + ".replay.txt"))
                {
                    PrintReplay(stats, rw);
                }

                if (verbose)
                {
                    PrintReplay(stats, Console.Out);
                }
            }

            using (var fs = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 20))
            using (var w = new Utf8JsonWriter(fs, new JsonWriterOptions { Indented = false }))
            {
                w.WriteStartObject();
                w.WriteNumber("pageSize", db.CbPage);
                w.WriteString("state", state);
                w.WriteStartObject("tables");
                foreach (var table in db.UserTables)
                {
                    WriteTable(w, db, table);
                }

                w.WriteEndObject();
                w.WriteEndObject();
            }

            var counters = log.Counters;

            var statLines = counters.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Value,10}  {kv.Key}").ToList();
            File.WriteAllLines(outPath + ".stats.txt", statLines);
            if (verbose)
            {
                Console.WriteLine($"Wrote {outPath}: state {state}, format {db.Header.Version}.{db.Header.DaeUpdateMajor}.{db.Header.DaeUpdateMinor}, page size {db.CbPage}, copy {(db.HeaderStatus == ShadowedHeaderStatus.PrimaryBad ? "shadow" : "primary")}");
                foreach (var t in db.UserTables)
                {
                    Console.WriteLine($"  table {t.Name}: {t.Columns.Count} columns, {t.Indexes.Count} indexes");
                }

                foreach (var ev in log.Events)
                {
                    Console.WriteLine($"  diagnostic {ev.Name}: {ev.Message}");
                }

                Console.WriteLine("Counters (also in " + outPath + ".stats.txt):");
                foreach (var line in statLines)
                {
                    Console.WriteLine("  " + line);
                }
            }

            return new DumpResult(0, state, stats, "", db.Diagnostics.CorrectedPages.Count, db.Diagnostics.BackstopConversions, "", db.Diagnostics.CatalogFromShadow);
        }
        catch (Exception ex) when (ex is EseException or InvalidOperationException or IOException)
        {
            string msg = $"{ex.GetType().Name}: {ex.Message}";
            if (verbose)
            {
                Console.Error.WriteLine($"EseNT.Cli: {msg}");
            }

            return new DumpResult(1, "error", null, msg, ErrorType: ex.GetType().Name);
        }
    }
}