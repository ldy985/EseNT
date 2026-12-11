using System.Globalization;
using System.Text;
using System.Text.Json;
using EseNT.Core;
using EseNT.Core.Exceptions;
using EseNT.Core.Log;
using EseNT.Core.Pages;
using EseNT.Core.Records;
using EseNT.Core.Redo;
using EseNT.Core.Schema;
using EseNT.Core.Storage;
using Microsoft.Extensions.Logging;

namespace EseNT.Cli;

/// <summary>
/// EseNT.Cli: <c>EseNT.Cli [--clean|--raw|--noundo] &lt;path-to-edb&gt; &lt;out.json&gt;</c> writes the schema and all rows of
/// all user tables (default: replay a dirty database, undo its uncommitted sessions; --clean refuses a dirty database,
/// --raw reads the pages as on disk, --noundo replays without undo; negative controls only).
/// <c>EseNT.Cli compare &lt;actual.json&gt; &lt;expected.json&gt;</c> compares two dumps cell by cell.
/// The remaining commands inspect pages, logs and replay. The checks against the engine's dumps are tests: they use the
/// dump and compare code of this class in-process (EseNT.Core.Tests, Checks.cs).
/// </summary>
internal static partial class Program
{
    /// <summary>How the database is opened for a dump (see the class summary).</summary>
    internal enum Mode
    {
        Auto,
        Clean,
        Raw,
        NoUndo,
    }

    internal static int Main(string[] args)
    {
        var mode = Mode.Auto;
        var rest = new List<string>();
        foreach (var a in args)
        {
            switch (a.ToLowerInvariant())
            {
                case "--clean": mode = Mode.Clean; break;
                case "--raw": mode = Mode.Raw; break;
                case "--noundo": mode = Mode.NoUndo; break;
                case "--streams": _useStreams = true; break;
                case "--lazy": _lazy = true; break;
                case "--streams=unnamed": _useStreams = true; _streamNames = StreamNames.None; break;
                case "--streams=path": _useStreams = true; _streamNames = StreamNames.FullPath; break;
                case "--streams=mixed": _useStreams = true; _streamNames = StreamNames.CheckpointOnly; break;
                default: rest.Add(a); break;
            }
        }

        args = rest.ToArray();
        if (args.Length == 3 && args[0].Equals("compare", StringComparison.OrdinalIgnoreCase))
        {
            return Compare(args[1], args[2]);
        }

        if (args.Length is 2 or 3 && args[0].Equals("validate", StringComparison.OrdinalIgnoreCase))
        {
            return ValidateContext(args[1], args.Length > 2 ? args[2] : null);
        }

        if (args.Length == 2 && args[0].Equals("selftest", StringComparison.OrdinalIgnoreCase))
        {
            return SelfTest(args[1]);
        }

        if (args.Length == 1 && args[0].Equals("lrtyp", StringComparison.OrdinalIgnoreCase))
        {
            return LrTypTable();
        }

        if (args.Length == 3 && args[0].Equals("logscan", StringComparison.OrdinalIgnoreCase))
        {
            return LogScan(args[1], args[2]);
        }

        if (args.Length == 2 && args[0].Equals("logstat", StringComparison.OrdinalIgnoreCase))
        {
            return LogStat(args[1]);
        }

        if (args.Length == 3 && args[0].Equals("pagedump", StringComparison.OrdinalIgnoreCase))
        {
            return PageDump(args[1], int.Parse(args[2], CultureInfo.InvariantCulture));
        }

        if (args.Length == 3 && args[0].Equals("replayscan", StringComparison.OrdinalIgnoreCase))
        {
            return ReplayScan(args[1], int.Parse(args[2], CultureInfo.InvariantCulture));
        }

        if (args.Length == 3 && args[0].Equals("replaypage", StringComparison.OrdinalIgnoreCase))
        {
            return ReplayPage(args[1], int.Parse(args[2], CultureInfo.InvariantCulture));
        }

        if (args.Length == 3 && args[0].Equals("strictcmp", StringComparison.OrdinalIgnoreCase))
        {
            var sr = ReplayStrict.Compare(args[1], args[2]);
            ReplayStrict.Write(Console.Out, sr);
            return sr.NonBenign == 0 ? 0 : 1;
        }

        if (args.Length == 3 && args[0].Equals("pagediff", StringComparison.OrdinalIgnoreCase))
        {
            return PageDiff(args[1], args[2]);
        }

        if (args.Length == 4 && args[0].Equals("roundtrip", StringComparison.OrdinalIgnoreCase))
        {
            return RoundTrip(args[1], int.Parse(args[2], CultureInfo.InvariantCulture), int.Parse(args[3], CultureInfo.InvariantCulture));
        }

        if (args.Length == 3 && args[0].Equals("replay", StringComparison.OrdinalIgnoreCase))
        {
            return Dump(args[1], args[2], mode);
        }

        if (args.Length == 3 && args[0].Equals("logdump", StringComparison.OrdinalIgnoreCase))
        {
            return LogDump(args[1], int.Parse(args[2], CultureInfo.InvariantCulture));
        }

        if (args.Length == 2)
        {
            return Dump(args[0], args[1], mode);
        }

        Console.Error.WriteLine("usage: EseNT.Cli [--clean|--raw|--noundo] <path-to-edb> <out.json>");
        Console.Error.WriteLine("       EseNT.Cli compare <actual.json> <expected.json>");
        Console.Error.WriteLine("       EseNT.Cli pagediff|strictcmp|validate|selftest|logscan|logstat|logdump|pagedump|replayscan|replaypage|roundtrip|replay|lrtyp ...");
        return 2;
    }

    /// <summary>Result of one dump: exit code, the state written to the file, replay counters (null when none), error text.</summary>
    internal sealed record DumpResult(int Rc, string State, ReplayStats? Stats, string Error, int Corrections = 0, int Backstops = 0, string ErrorType = "", bool CatalogFromShadow = false);

    internal static int Dump(string edbPath, string outPath, Mode mode)
    {
        var r = DumpCore(edbPath, outPath, mode, verbose: true);
        return r.Rc;
    }

    /// <summary>
    /// --streams: every file is handed to the library as a plain (non-file) stream that returns short reads, through an
    /// <see cref="EseContext"/> built by hand. Proves the library needs no file system access of its own.
    /// </summary>
    internal static bool _useStreams;

    /// <summary>
    /// --lazy: rows are read as the library does by default (deferred long values), and each long value is then pulled
    /// through its stream in odd-sized pieces (after a seek to its tail and back), so a dump made this way must equal the
    /// dump made without the flag, which asks the library to materialize every long value.
    /// </summary>
    internal static bool _lazy;

    internal static readonly EseReadOptions LazyRead = new() { LongValues = EseLongValueMode.Deferred };

    /// <summary>Reads a deferred long value through its stream and decodes it; other values pass through.</summary>
    internal static object? Materialize(object? v)
    {
        switch (v)
        {
            case EseLongValue lv:
            {
                using Stream s = lv.OpenRead();
                if (s.Length != lv.Size)
                {
                    throw new InvalidOperationException("stream length differs from EseLongValue.Size");
                }

                // The declared size is not trusted for allocation (a damaged root can declare 4 GB): the copy grows as bytes arrive.
                byte[] tail = new byte[Math.Min(10, s.Length)];
                s.Seek(-tail.Length, SeekOrigin.End);
                s.ReadExactly(tail);
                s.Position = 0;
                using var collected = new MemoryStream();
                byte[] piece = new byte[777];
                for (int n; (n = s.Read(piece, 0, piece.Length)) > 0;)
                {
                    collected.Write(piece, 0, n);
                }

                byte[] all = collected.ToArray();
                if (all.Length != s.Length || !all.AsSpan(all.Length - tail.Length).SequenceEqual(tail))
                {
                    throw new InvalidOperationException("long value stream: tail read after seek differs from sequential read");
                }

                return lv.Decode(all);
            }

            case object?[] arr:
            {
                var copy = new object?[arr.Length];
                for (int i = 0; i < arr.Length; i++)
                {
                    copy[i] = Materialize(arr[i]);
                }

                return copy;
            }

            default:
                return v;
        }
    }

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
    internal static void WriteTable(Utf8JsonWriter w, EseDatabase db, TableDef table)
    {
        w.WriteStartObject(table.Name);

        w.WriteStartArray("columns");
        foreach (var c in table.Columns)
        {
            w.WriteStartObject();
            w.WriteString("name", c.Name);
            w.WriteNumber("columnid", c.ColumnId);
            w.WriteNumber("coltyp", unchecked((int)c.Coltyp));
            w.WriteString("coltypName", ColtypName(c.Coltyp));
            w.WriteNumber("cbMax", c.CbMax);
            w.WriteNumber("grbit", (uint)c.Grbit);
            w.WriteString("grbitNames", GrbitNames((uint)c.Grbit));
            w.WriteNumber("cp", (ushort)c.CodePage);
            w.WriteBoolean("inheritedFromTemplate", c.InheritedFromTemplate);
            w.WriteEndObject();
        }

        w.WriteEndArray();

        w.WriteStartArray("indexes");
        foreach (var idx in table.Indexes)
        {
            w.WriteStartObject();
            w.WriteString("name", idx.Name);
            w.WriteString("flags", IndexFlagNames((uint)idx.Grbit));
            w.WriteString("key", KeyString(table, idx));
            w.WriteStartArray("segments");
            foreach (var seg in idx.Segments)
            {
                w.WriteStartObject();
                w.WriteString("column", table.TryGetColumn(seg.ColumnId, out ColumnDef? segColumn) ? segColumn.Name : $"?{seg.ColumnId}");
                w.WriteBoolean("ascending", seg.Ascending);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
        }

        w.WriteEndArray();

        w.WriteStartArray("rows");
        foreach (var row in db.ReadRows(table, _lazy ? LazyRead : EseReadOptions.Materialized))
        {
            w.WriteStartObject();
            for (int i = 0; i < table.Columns.Count; i++)
            {
                w.WritePropertyName(table.Columns[i].Name);
                WriteValue(w, _lazy ? Materialize(row.Values[i]) : row.Values[i]);
            }

            w.WriteEndObject();
        }

        w.WriteEndArray();
        w.WriteEndObject();
    }

    internal static void WriteValue(Utf8JsonWriter w, object? v)
    {
        switch (v)
        {
            case null:
                w.WriteNullValue();
                break;
            case bool b:
                w.WriteBooleanValue(b);
                break;
            case byte by:
                w.WriteNumberValue(by);
                break;
            case short s:
                w.WriteNumberValue(s);
                break;
            case ushort us:
                w.WriteNumberValue(us);
                break;
            case int i:
                w.WriteNumberValue(i);
                break;
            case uint ui:
                w.WriteNumberValue(ui);
                break;
            case long l:
                w.WriteNumberValue(l);
                break;
            case ulong ul:
                w.WriteNumberValue(ul);
                break;
            case float f:
                if (float.IsFinite(f) && !(f == 0 && float.IsNegative(f)))
                {
                    w.WriteNumberValue(f);
                }
                else
                {
                    w.WriteStartObject();
                    w.WriteString("bits", BitConverter.SingleToUInt32Bits(f).ToString("x8", CultureInfo.InvariantCulture));
                    w.WriteEndObject();
                }

                break;
            case double d:
                if (double.IsFinite(d) && !(d == 0 && double.IsNegative(d)))
                {
                    w.WriteNumberValue(d);
                }
                else
                {
                    w.WriteStartObject();
                    w.WriteString("bits", BitConverter.DoubleToUInt64Bits(d).ToString("x16", CultureInfo.InvariantCulture));
                    w.WriteEndObject();
                }

                break;
            case EseDateTime edt:
                // The raw 8-byte double is authoritative ("bits"); "iso" is informational and empty when the value has no DateTime.
                w.WriteStartObject();
                w.WriteString("bits", edt.Bits.ToString("x16", CultureInfo.InvariantCulture));
                w.WriteString("iso", edt.Iso);
                w.WriteEndObject();
                break;
            case EseRawText rt:
                w.WriteStartObject();
                w.WriteNumber("cp", (ushort)rt.CodePage);
                w.WriteString("hex", Convert.ToHexStringLower(rt.Bytes));
                w.WriteEndObject();
                break;
            case Guid g:
                w.WriteStringValue(g.ToString());
                break;
            case string str:
                if (IsWellFormedUtf16(str))
                {
                    w.WriteStringValue(str);
                }
                else
                {
                    // Lone surrogates cannot be written as a JSON string without changing them: write the UTF-16 code units.
                    var raw = new byte[str.Length * 2];
                    for (int k = 0; k < str.Length; k++)
                    {
                        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(k * 2), str[k]);
                    }

                    w.WriteStartObject();
                    w.WriteString("utf16le", Convert.ToHexStringLower(raw));
                    w.WriteEndObject();
                }

                break;
            case byte[] bytes:
                w.WriteStringValue(Convert.ToHexStringLower(bytes));
                break;
            case object?[] list:
                w.WriteStartArray();
                foreach (var item in list)
                {
                    WriteValue(w, item);
                }

                w.WriteEndArray();
                break;
            default:
                throw new InvalidOperationException($"unexpected value type {v.GetType()}");
        }
    }

    internal static bool IsWellFormedUtf16(string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= s.Length || !char.IsLowSurrogate(s[i + 1]))
                {
                    return false;
                }

                i++;
            }
            else if (char.IsLowSurrogate(c))
            {
                return false;
            }
        }

        return true;
    }

    internal static string ColtypName(JetColtyp t) => t switch
    {
        JetColtyp.Bit => "Bit",
        JetColtyp.UnsignedByte => "UnsignedByte",
        JetColtyp.Short => "Short",
        JetColtyp.Long => "Long",
        JetColtyp.Currency => "Currency",
        JetColtyp.IEEESingle => "IEEESingle",
        JetColtyp.IEEEDouble => "IEEEDouble",
        JetColtyp.DateTime => "DateTime",
        JetColtyp.Binary => "Binary",
        JetColtyp.Text => "Text",
        JetColtyp.LongBinary => "LongBinary",
        JetColtyp.LongText => "LongText",
        JetColtyp.Slv => "SLV",
        JetColtyp.UnsignedLong => "UnsignedLong",
        JetColtyp.LongLong => "LongLong",
        JetColtyp.Guid => "GUID",
        JetColtyp.UnsignedShort => "UnsignedShort",
        JetColtyp.UnsignedLongLong => "UnsignedLongLong",
        _ => ((int)t).ToString(CultureInfo.InvariantCulture),
    };

    internal static string GrbitNames(uint g)
    {
        var names = new List<string>();
        void Add(uint bit, string name)
        {
            if ((g & bit) != 0)
            {
                names.Add(name);
            }
        }

        Add(0x1, "ColumnFixed");
        Add(0x2, "ColumnTagged");
        Add(0x4, "ColumnNotNULL");
        Add(0x8, "ColumnVersion");
        Add(0x10, "ColumnAutoincrement");
        Add(0x400, "ColumnMultiValued");
        Add(0x800, "ColumnEscrowUpdate");
        Add(0x4000, "ColumnFinalize");
        Add(0x8000, "ColumnUserDefinedDefault");
        Add(0x20000, "ColumnDeleteOnZero");
        Add(0x80000, "ColumnCompressed");
        Add(0x100000, "ColumnEncrypted");
        return names.Count == 0 ? "None" : string.Join(", ", names);
    }

    internal static string IndexFlagNames(uint g)
    {
        var names = new List<string>();
        void Add(uint bit, string name)
        {
            if ((g & bit) != 0)
            {
                names.Add(name);
            }
        }

        Add(0x1, "IndexUnique");
        Add(0x2, "IndexPrimary");
        Add(0x4, "IndexDisallowNull");
        Add(0x8, "IndexIgnoreNull");
        Add(0x20, "IndexIgnoreAnyNull");
        Add(0x40, "IndexIgnoreFirstNull");
        Add(0x400, "IndexSortNullsHigh");
        Add(0x1000, "IndexTuples");
        Add(0x4000, "IndexCrossProduct");
        Add(0x8000, "IndexKeyMost");
        Add(0x10000, "IndexDisallowTruncation");
        Add(0x20000, "IndexNestedTable");
        Add(0x40000, "IndexDotNetGuid");
        Add(0x100000, "IndexDeferredPopulate");
        uint unnamed = g & ~0x17D46FU;
        if (unnamed != 0)
        {
            names.Add("0x" + unnamed.ToString("X", CultureInfo.InvariantCulture));
        }

        return names.Count == 0 ? "None" : string.Join(", ", names);
    }

    internal static string KeyString(TableDef table, IndexDef idx)
    {
        var sb = new StringBuilder();
        foreach (var seg in idx.Segments)
        {
            sb.Append(seg.Ascending ? '+' : '-');
            sb.Append(table.TryGetColumn(seg.ColumnId, out ColumnDef? segColumn) ? segColumn.Name : "?");
        }

        return sb.ToString();
    }

    // ---------------------------------------------------------------- selftest

    /// <summary>
    /// Checks the B-tree and catalog independently of the dump: every page checksum, every key of every user tree is
    /// found by Seek with its data, the key after each key is the next node, and the catalog facts are printed.
    /// </summary>
    internal static int SelfTest(string path)
    {
        var counterLog = new CounterLog();
        using var db = EseDatabase.Open(path, new EseOpenOptions { LoggerFactory = counterLog });
        var scan = db.VerifyAllPages();
        Console.WriteLine($"pages after header: {scan.Total}, all-zero {scan.Zero}, checksum ok {scan.Ok}, bad {scan.Bad} {scan.FirstFailure}");
        int failures = scan.Bad;
        foreach (var t in db.UserTables)
        {
            Console.WriteLine($"table {t.Name}: objid {t.Objid}, pgnoFDP {t.PgnoFdp}, LV pgnoFDP {t.LvPgnoFdp} (objid {t.LvObjid}), LVChunkMax {t.LvChunkMax}");
            foreach (var c in t.Columns)
            {
                string def = c.DefaultValue is null ? "-" : Convert.ToHexStringLower(c.DefaultValue);
                Console.WriteLine($"  col {c.Name} id {c.ColumnId} type {unchecked((int)c.Coltyp)} offset {c.FixedOffset} cbMax {c.CbMax} cp {(ushort)c.CodePage} flags 0x{(uint)c.FieldFlags:X} default {def}");
            }

            foreach (var idx in t.Indexes)
            {
                Console.WriteLine($"  index {idx.Name} pgnoFDP {idx.PgnoFdp} objid {idx.Objid} fidb 0x{(ushort)idx.Fidb:X} fIDX 0x{(ushort)idx.FIdx:X} key {KeyString(t, idx)}");
            }

            if (t.ObjectFlags.HasFlag(ObjectFlags.TableTemplate))
            {
                continue;
            }

            var entries = new List<(byte[] Key, byte[] Data)>();
            var cur = new BTreeCursor(db, t.PgnoFdp, t.Objid);
            if (cur.MoveFirst())
            {
                do
                {
                    entries.Add((cur.Key.ToArray(), cur.Data.ToArray()));
                }
                while (cur.MoveNext());
            }

            int exactOk = 0, exactBad = 0, betweenOk = 0, betweenBad = 0;
            for (int i = 0; i < entries.Count; i++)
            {
                var seek = new BTreeCursor(db, t.PgnoFdp, t.Objid);
                if (seek.Seek(entries[i].Key) && seek.Data.SequenceEqual(entries[i].Data))
                {
                    exactOk++;
                }
                else
                {
                    exactBad++;
                }

                if (i + 1 < entries.Count)
                {
                    var probeKey = entries[i].Key.Concat(new byte[] { 0 }).ToArray();
                    var probe = new BTreeCursor(db, t.PgnoFdp, t.Objid);
                    probe.Seek(probeKey);
                    if (probe.Key.SequenceEqual(entries[i + 1].Key))
                    {
                        betweenOk++;
                    }
                    else
                    {
                        betweenBad++;
                    }
                }
            }

            Console.WriteLine($"  nodes {entries.Count}: seek-exact ok {exactOk} bad {exactBad}; between-probe ok {betweenOk} bad {betweenBad}");
            failures += exactBad + betweenBad;
        }

        Console.WriteLine(failures == 0 ? "SELFTEST OK" : $"SELFTEST FAILURES: {failures}");
        foreach (var kv in counterLog.Counters.Where(kv => IsLogCounter(kv.Key)))
        {
            Console.WriteLine($"  {kv.Value,10}  {kv.Key}");
        }

        return failures == 0 ? 0 : 1;
    }

    // ---------------------------------------------------------------- compare

    internal sealed class Tally
    {
        public long Compared;
        public long Mismatches;
    }

    /// <summary>Cells where the expected value is a legacy ISO DateTime string (older expected.json files).</summary>
    internal static long _legacyIsoCells;

    internal static int Compare(string actualPath, string expectedPath)
    {
        using var actualDoc = JsonDocument.Parse(File.ReadAllBytes(actualPath));
        using var expectedDoc = JsonDocument.Parse(File.ReadAllBytes(expectedPath));
        _legacyIsoCells = 0;
        var actualTables = actualDoc.RootElement.GetProperty("tables");
        var expectedTables = expectedDoc.RootElement.GetProperty("tables");

        long totalCompared = 0, totalMismatch = 0;
        var detailsShown = 0;

        // Page size (a dump of the wrong geometry is a different database).
        if (expectedDoc.RootElement.TryGetProperty("pageSize", out var epz))
        {
            totalCompared++;
            if (!actualDoc.RootElement.TryGetProperty("pageSize", out var apz) || !JsonEq(epz, apz))
            {
                totalMismatch++;
                Console.WriteLine($"  MISMATCH pageSize: expected {epz.GetRawText()}");
            }
        }

        // Both directions: a table present only in the actual dump is as wrong as one missing from it.
        foreach (var at0 in actualTables.EnumerateObject())
        {
            totalCompared++;
            if (!expectedTables.TryGetProperty(at0.Name, out _))
            {
                Console.WriteLine($"TABLE {at0.Name}\n  EXTRA table in actual dump (not in expected)");
                totalMismatch++;
            }
        }

        foreach (var et in expectedTables.EnumerateObject())
        {
            string tname = et.Name;
            Console.WriteLine($"TABLE {tname}");
            if (!actualTables.TryGetProperty(tname, out var at))
            {
                Console.WriteLine("  MISSING in actual dump");
                totalMismatch++;
                continue;
            }

            var schemaTally = new Tally();
            var colTallies = new Dictionary<string, Tally>(StringComparer.Ordinal);
            CompareSchema(et.Value, at, schemaTally, tname);
            var expRows = et.Value.GetProperty("rows");
            var actRows = at.GetProperty("rows");
            int eCount = expRows.GetArrayLength();
            int aCount = actRows.GetArrayLength();
            Console.WriteLine($"  rows: expected {eCount}, actual {aCount}");

            var expColumns = et.Value.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("name").GetString()!).ToList();
            var expSet = expColumns.ToHashSet(StringComparer.Ordinal);
            var actColumns = at.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("name").GetString()!).ToList();
            foreach (var cn in expColumns)
            {
                colTallies[cn] = new Tally();
            }

            int n = Math.Min(eCount, aCount);
            var eArr = expRows.EnumerateArray().ToArray();
            var aArr = actRows.EnumerateArray().ToArray();
            for (int i = 0; i < n; i++)
            {
                foreach (var cn in expColumns)
                {
                    var tally = colTallies[cn];
                    tally.Compared++;
                    if (!eArr[i].TryGetProperty(cn, out var ev))
                    {
                        tally.Mismatches++;
                        Console.WriteLine($"    MALFORMED expected: {tname} row {i} has no cell {cn}");
                        continue;
                    }

                    if (!aArr[i].TryGetProperty(cn, out var av))
                    {
                        tally.Mismatches++;
                        ShowDetail(ref detailsShown, tname, i, cn, ev, "<absent>");
                        continue;
                    }

                    if (!JsonEq(ev, av))
                    {
                        tally.Mismatches++;
                        ShowDetail(ref detailsShown, tname, i, cn, ev, av);
                    }
                }

                // A cell in the actual row that is not an expected column.
                foreach (var ap in aArr[i].EnumerateObject())
                {
                    if (!expSet.Contains(ap.Name))
                    {
                        schemaTally.Compared++;
                        schemaTally.Mismatches++;
                        if (detailsShown < 25)
                        {
                            detailsShown++;
                            Console.WriteLine($"    EXTRA cell {tname} row {i} column {ap.Name} (not in expected)");
                        }
                    }
                }
            }

            // Rows missing or extra count as mismatches on every expected column.
            long missing = Math.Max(0, eCount - aCount);
            long extra = Math.Max(0, aCount - eCount);
            foreach (var cn in expColumns)
            {
                colTallies[cn].Compared += missing;
                colTallies[cn].Mismatches += missing;
            }

            Console.WriteLine($"  {"column",-22} {"compared",10} {"mismatch",10}");
            long tCompared = 0, tMismatch = 0;
            foreach (var cn in expColumns)
            {
                var tl = colTallies[cn];
                Console.WriteLine($"  {cn,-22} {tl.Compared,10} {tl.Mismatches,10}");
                tCompared += tl.Compared;
                tMismatch += tl.Mismatches;
            }

            if (extra > 0)
            {
                Console.WriteLine($"  EXTRA rows in actual: {extra}");
                tMismatch += extra * Math.Max(1, expColumns.Count);
                tCompared += extra * Math.Max(1, expColumns.Count);
            }

            Console.WriteLine($"  schema items compared {schemaTally.Compared}, mismatches {schemaTally.Mismatches}");
            Console.WriteLine($"  table total: values compared {tCompared}, mismatches {tMismatch}");
            totalCompared += tCompared + schemaTally.Compared;
            totalMismatch += tMismatch + schemaTally.Mismatches;
        }

        if (_legacyIsoCells > 0)
        {
            Console.WriteLine($"NOTE {_legacyIsoCells} expected DateTime cells are legacy ISO strings (compared with the 100 ns ISO rendering of the raw double)");
        }

        Console.WriteLine($"TOTAL values+schema compared {totalCompared}, mismatches {totalMismatch}");
        return totalMismatch == 0 ? 0 : 1;
    }

    internal static void ShowDetail(ref int shown, string table, int row, string column, JsonElement expected, object actual)
    {
        if (shown >= 25)
        {
            return;
        }

        shown++;
        string av = actual is string s && s == "<absent>" ? s : Trunc(actual is JsonElement je ? je.GetRawText() : actual.ToString() ?? "null");
        Console.WriteLine($"    MISMATCH {table} row {row} column {column}: expected {Trunc(expected.GetRawText())} actual {av}");
    }

    internal static string Trunc(string s) => s.Length <= 160 ? s : s[..160] + "...";

    internal static void CompareSchema(JsonElement exp, JsonElement act, Tally tally, string table)
    {
        var actCols = act.GetProperty("columns").EnumerateArray().ToDictionary(c => c.GetProperty("name").GetString()!, c => c);
        var expCols = exp.GetProperty("columns").EnumerateArray().ToDictionary(c => c.GetProperty("name").GetString()!, c => c);
        foreach (var name in actCols.Keys.Where(k => !expCols.ContainsKey(k)))
        {
            tally.Compared++;
            tally.Mismatches++;
            Console.WriteLine($"    SCHEMA {table}.{name}: column present in actual only");
        }

        foreach (var ec in exp.GetProperty("columns").EnumerateArray())
        {
            string name = ec.GetProperty("name").GetString()!;
            if (!actCols.TryGetValue(name, out var ac))
            {
                tally.Compared++;
                tally.Mismatches++;
                Console.WriteLine($"    SCHEMA {table}.{name}: column missing in actual");
                continue;
            }

            foreach (var key in new[] { "columnid", "coltyp", "cbMax", "grbit", "cp", "inheritedFromTemplate" })
            {
                if (!ec.TryGetProperty(key, out var ev))
                {
                    if (key != "inheritedFromTemplate")
                    {
                        tally.Compared++;
                        tally.Mismatches++;
                        Console.WriteLine($"    SCHEMA {table}.{name}.{key}: absent in expected");
                    }

                    continue;
                }

                tally.Compared++;
                if (!ac.TryGetProperty(key, out var av) || !JsonEq(ev, av))
                {
                    tally.Mismatches++;
                    Console.WriteLine($"    SCHEMA {table}.{name}.{key}: expected {ev.GetRawText()} actual {(ac.TryGetProperty(key, out var a2) ? a2.GetRawText() : "<absent>")}");
                }
            }
        }

        var actIdx = act.GetProperty("indexes").EnumerateArray().ToDictionary(i => i.GetProperty("name").GetString()!, i => i);
        var expIdx = exp.GetProperty("indexes").EnumerateArray().ToDictionary(i => i.GetProperty("name").GetString()!, i => i);
        foreach (var name in actIdx.Keys.Where(k => !expIdx.ContainsKey(k)))
        {
            tally.Compared++;
            tally.Mismatches++;
            Console.WriteLine($"    SCHEMA {table}.index {name}: present in actual only");
        }

        foreach (var ei in exp.GetProperty("indexes").EnumerateArray())
        {
            string name = ei.GetProperty("name").GetString()!;
            if (!actIdx.TryGetValue(name, out var ai))
            {
                tally.Compared++;
                tally.Mismatches++;
                Console.WriteLine($"    SCHEMA {table}.index {name}: missing in actual");
                continue;
            }

            foreach (var key in new[] { "flags", "key", "segments" })
            {
                if (!ei.TryGetProperty(key, out var ev))
                {
                    continue;
                }

                tally.Compared++;
                bool same = ai.TryGetProperty(key, out var av) && JsonEq(ev, av);
                if (!same && key == "flags" && ev.ValueKind == JsonValueKind.String && av.ValueKind == JsonValueKind.String &&
                    uint.TryParse(ev.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out uint evBits))
                {
                    // The oracle prints the managed enum; a combination with a bit the enum has no name for comes out as a number.
                    same = IndexFlagNames(evBits) == av.GetString();
                }

                if (!same)
                {
                    tally.Mismatches++;
                    Console.WriteLine($"    SCHEMA {table}.index {name}.{key}: expected {ev.GetRawText()} actual {(ai.TryGetProperty(key, out var a2) ? a2.GetRawText() : "<absent>")}");
                }
            }
        }
    }

    /// <summary>Lists visible (not fNDDeleted) nodes with at least minData data bytes on every replayed page.</summary>
    internal static int ReplayScan(string edbPath, int minData)
    {
        var (db, _) = EseDatabase.OpenWithReplay(edbPath);
        foreach (var (pgno, pg) in db.Overlay!.Entries.OrderBy(kv => kv.Key).Select(kv => (kv.Key, kv.Value)))
        {
            for (int i = 0; i < pg.Nodes.Count; i++)
            {
                var n = pg.Nodes[i];
                if (!n.Flags.HasFlag(NodeFlags.Deleted) && n.Data.Length >= minData)
                {
                    Console.WriteLine($"page {pgno} objid {pg.ObjidFdp} leaf {pg.Flags.HasFlag(PageFlags.Leaf)} iline {i} flags 0x{(byte)n.Flags:X} key {Convert.ToHexString(n.Key)} data {n.Data.Length} head {Convert.ToHexString(n.Data.AsSpan(0, Math.Min(8, n.Data.Length)))} last {pg.LastTouch}");
                }
            }
        }

        return 0;
    }

    /// <summary>Prints one replayed page: header, tag 0 prefix and every node key and data (hex).</summary>
    internal static int ReplayPage(string edbPath, int pgno)
    {
        var (db, _) = EseDatabase.OpenWithReplay(edbPath);
        var pg = db.Overlay!.Get(db, (uint)pgno);
        Console.WriteLine($"page {pgno} dbtime {pg.Dbtime} flags 0x{(uint)pg.Flags:X} objid {pg.ObjidFdp} extHdr {Convert.ToHexString(pg.ExternalHeader)} nodes {pg.Nodes.Count} opaque {pg.Opaque} last {pg.LastTouch}");
        for (int i = 0; i < pg.Nodes.Count; i++)
        {
            var n = pg.Nodes[i];
            Console.WriteLine($"  [{i,3}] flags 0x{(byte)n.Flags:X} key {Convert.ToHexString(n.Key)} data {Convert.ToHexString(n.Data)}");
        }

        return 0;
    }

    /// <summary>
    /// Compares every page of the replay result (overlay over the dirty file) with a recovered file, by logical content:
    /// flags, objidFDP, prev/next, nodes (key, data, node flags 0x1/0x2). Checksum, dbtime, free space and tag 0 are ignored.
    /// Reports the number of differing pages and the first differences with the record that last touched the page.
    /// </summary>
    internal static int PageDiff(string dirtyPath, string recoveredPath)
    {
        var (dirty, stats) = EseDatabase.OpenWithReplay(dirtyPath, options: new EseOpenOptions { ReplayStopOnError = true });
        Console.WriteLine(stats.Error is null ? "replay: complete" : $"replay stopped: {stats.Error}");
        using var recovered = EseDatabase.Open(recoveredPath);
        using (dirty)
        {
            int pageSize = dirty.CbPage;
            long pages = new FileInfo(recoveredPath).Length / pageSize - 1;
            int compared = 0, differ = 0, shown = 0, unreadable = 0, opaque = 0;
            var categories = new Dictionary<string, int>(StringComparer.Ordinal);
            var examples = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int pgno = 0; pgno < pages; pgno++)
            {
                bool inOverlay = dirty.Overlay!.TryGet((uint)pgno, out var o);
                EseNT.Core.Redo.PageImage? ov, rc;
                try
                {
                    ov = inOverlay ? o! : dirty.LoadPageForReplay((uint)pgno);
                    rc = recovered.LoadPageForReplay((uint)pgno);
                }
                catch (EseCorruptException ex)
                {
                    unreadable++;
                    if (unreadable <= 5)
                    {
                        Console.WriteLine($"page {pgno}: not comparable: {ex.Message}");
                    }

                    continue;
                }

                if (ov.Nodes.Count == 0 && ov.Dbtime == 0 && rc.Nodes.Count == 0 && rc.Dbtime == 0)
                {
                    continue;
                }

                if (ov!.Opaque)
                {
                    opaque++;
                    continue;
                }

                compared++;
                string? why = LogicalDiff(ov!, rc!);
                if (why is null)
                {
                    continue;
                }

                differ++;
                string category = System.Text.RegularExpressions.Regex.Replace(why, @"0x[0-9A-Fa-f]+|\d+", "#");
                categories[category] = categories.GetValueOrDefault(category) + 1;
                if (!examples.ContainsKey(category))
                {
                    string last = inOverlay ? o!.LastTouch : "(file state, not replayed)";
                    examples[category] = $"page {pgno}: {why}; last touched by: {last}";
                }

                if (shown < 20)
                {
                    shown++;
                    string last = inOverlay ? o!.LastTouch : "(file state, not replayed)";
                    Console.WriteLine($"page {pgno}: {why}; last touched by: {last}");
                }
            }

            Console.WriteLine($"pagediff: {compared} non-empty pages compared, {differ} differ, {unreadable} not comparable, {opaque} opaque space-tree pages skipped; overlay pages {dirty.Overlay!.Count}");
            foreach (var (category, count) in categories.OrderByDescending(kv => kv.Value))
            {
                Console.WriteLine($"  category {count,6} pages: {category}");
                Console.WriteLine($"           first: {examples[category]}");
            }

            return differ == 0 ? 0 : 1;
        }
    }

    /// <summary>Returns the first logical difference between two page images, or null when they agree.</summary>
    internal static string? LogicalDiff(EseNT.Core.Redo.PageImage a, EseNT.Core.Redo.PageImage b)
    {
        const uint maskFlushType = 0x18000; // cpage.hxx: flush type bits, ignored by pagediff
        if (((uint)a.Flags & ~maskFlushType) != ((uint)b.Flags & ~maskFlushType)) return $"flags 0x{(uint)a.Flags:X} vs 0x{(uint)b.Flags:X}";
        if (a.ObjidFdp != b.ObjidFdp) return $"objid {a.ObjidFdp} vs {b.ObjidFdp}";
        if (a.PgnoPrev != b.PgnoPrev || a.PgnoNext != b.PgnoNext) return $"links {a.PgnoPrev}/{a.PgnoNext} vs {b.PgnoPrev}/{b.PgnoNext}";
        if (a.Nodes.Count != b.Nodes.Count) return $"node count {a.Nodes.Count} vs {b.Nodes.Count}";
        for (int i = 0; i < a.Nodes.Count; i++)
        {
            var x = a.Nodes[i];
            var y = b.Nodes[i];
            if (!x.Key.AsSpan().SequenceEqual(y.Key)) return $"node {i} key differs";
            if (!x.Data.AsSpan().SequenceEqual(y.Data)) return $"node {i} data differs ({x.Data.Length} vs {y.Data.Length} bytes)";
            if (((byte)x.Flags & 3) != ((byte)y.Flags & 3)) return $"node {i} flags 0x{(byte)x.Flags:X} vs 0x{(byte)y.Flags:X}";
        }

        return null;
    }

    /// <summary>Checks PageImage.FromBytes/ToBytes round trips for pages [from, to] (read-only; reports mismatches).</summary>
    internal static int RoundTrip(string edbPath, int from, int to)
    {
        using var db = EseDatabase.OpenRawDirty(edbPath);
        int bad = 0, n = 0;
        for (int pgno = from; pgno <= to; pgno++)
        {
            var img = db.LoadPageForReplay((uint)pgno);
            if (img.Nodes.Count == 0 && img.Dbtime == 0)
            {
                continue;
            }

            n++;
            var bytes = img.ToBytes();
            var back = EseNT.Core.Redo.PageImage.FromBytes((uint)pgno, db.CbPage, bytes);
            bool same = back.Dbtime == img.Dbtime && back.Flags == img.Flags && back.ObjidFdp == img.ObjidFdp
                && back.PgnoPrev == img.PgnoPrev && back.PgnoNext == img.PgnoNext && back.Nodes.Count == img.Nodes.Count
                && back.ExternalHeader.AsSpan().SequenceEqual(img.ExternalHeader);
            for (int i = 0; same && i < img.Nodes.Count; i++)
            {
                same = back.Nodes[i].Key.AsSpan().SequenceEqual(img.Nodes[i].Key) && back.Nodes[i].Data.AsSpan().SequenceEqual(img.Nodes[i].Data)
                    && ((byte)back.Nodes[i].Flags & 3) == ((byte)img.Nodes[i].Flags & 3);
            }

            if (!same)
            {
                bad++;
                if (bad <= 5)
                {
                    int di = -1; for (int i = 0; i < img.Nodes.Count; i++) { if (!back.Nodes[i].Key.AsSpan().SequenceEqual(img.Nodes[i].Key) || !back.Nodes[i].Data.AsSpan().SequenceEqual(img.Nodes[i].Data) || ((byte)back.Nodes[i].Flags & 3) != ((byte)img.Nodes[i].Flags & 3)) { di = i; break; } }
                    Console.WriteLine($"page {pgno}: round trip differs (dbtime {img.Dbtime}/{back.Dbtime}, extHdr {img.ExternalHeader.Length}/{back.ExternalHeader.Length}, first node diff {di}: flags {(di >= 0 ? (byte)img.Nodes[di].Flags + "/" + (byte)back.Nodes[di].Flags : "-")}, keylen {(di >= 0 ? img.Nodes[di].Key.Length + "/" + back.Nodes[di].Key.Length : "-")}, datalen {(di >= 0 ? img.Nodes[di].Data.Length + "/" + back.Nodes[di].Data.Length : "-")})");
                }
            }
        }

        Console.WriteLine($"round trip: {n} non-empty pages, {bad} differ");
        return bad == 0 ? 0 : 1;
    }

    /// <summary>Prints one page of the file (header fields, tags, node keys and sizes), read-only.</summary>
    internal static int PageDump(string edbPath, int pgno)
    {
        using var db = EseDatabase.OpenRawDirty(edbPath);
        var img = db.LoadPageForReplay((uint)pgno);
        Console.WriteLine($"page {pgno}: dbtime {img.Dbtime} flags 0x{(uint)img.Flags:X} objid {img.ObjidFdp} prev {img.PgnoPrev} next {img.PgnoNext} ctagReserved {img.CtagReserved} nodes {img.Nodes.Count} extHdr {img.ExternalHeader.Length}");
        for (int i = 0; i < img.Nodes.Count; i++)
        {
            var n = img.Nodes[i];
            Console.WriteLine($"  [{i,3}] flags 0x{(byte)n.Flags:X} key {Convert.ToHexString(n.Key)} data {n.Data.Length}B");
        }

        return 0;
    }

    /// <summary>Prints the replay counters per lrtyp (applied, skipped by dbtime, consumed by macro, unimplemented).</summary>
    internal static void PrintReplay(ReplayStats rs, TextWriter w)
    {
        w.WriteLine("replay: lrtyp  seen  applied  skippedDbtime  consumedByMacro  spaceOnly  preimage  newPageOnly  ignored  unimplemented  undone");
        foreach (var t in rs.Seen.Keys.Union(rs.Applied.Keys).Union(rs.Unimplemented.Keys).Union(rs.Undone.Keys).Order())
        {
            w.WriteLine($"  {(byte)t,4} {rs.Seen.GetValueOrDefault(t),8} {rs.Applied.GetValueOrDefault(t),8} {rs.SkippedDbtime.GetValueOrDefault(t),8} {rs.Consumed.GetValueOrDefault(t),8} {rs.SpaceOnly.GetValueOrDefault(t),8} {rs.PreimageUsed.GetValueOrDefault(t),8} {rs.NewPageOnly.GetValueOrDefault(t),8} {rs.Ignored.GetValueOrDefault(t),7} {rs.Unimplemented.GetValueOrDefault(t),13} {rs.Undone.GetValueOrDefault(t),8}");
        }

        w.WriteLine($"replay: pages changed {rs.PagesChanged}, open sessions (procid, level) {string.Join(" ", rs.OpenSessions)}, open macros {rs.OpenMacros}" + (rs.Error is null ? "" : $", error: {rs.Error}"));
    }

    /// <summary>Prints records from the redo start (the first ones), with the common LRPAGE_ fields.</summary>
    /// <summary>Prints the lrtyp classification table (LogRecordTable) as Markdown rows.</summary>
    internal static int LrTypTable()
    {
        Console.WriteLine("| lrtyp | class | reason |");
        Console.WriteLine("|---|---|---|");
        for (int t = 0; t <= 101; t++)
        {
            var (cls, reason) = LogRecordTable.Classify((LrType)t);
            Console.WriteLine($"| {t} | {cls} | {reason} |");
        }

        Console.WriteLine("| 102 and above | NotImplemented | lrtyp above lrtypMax (102): unknown record type |");
        return 0;
    }

    internal static int LogDump(string edbPath, int max)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(edbPath))!;
        string baseName = Path.GetFileNameWithoutExtension(Directory.GetFiles(dir, "*.chk").Single());
        var cp = ReplayHeader.ReadCheckpoint(Directory.GetFiles(dir, "*.chk").Single());
        var (_, gmax, _) = ReplayHeader.ReadDbHeaderGenerations(edbPath);
        var log = LogStream.Open(dir, baseName);
        int n = 0;
        foreach (var rec in log.ReadFrom(cp.LgposCheckpoint, gmax))
        {
            var d = rec.Data;
            string text = d[0] switch
            {
                5 or 53 => $"Begin proc={BitConverter.ToUInt16(d, 1)} from={d[3] & 0xF} to={(d[3] >> 4) + (d[3] & 0xF)}",
                6 or 7 => $"Commit/Rollback proc={BitConverter.ToUInt16(d, 1)} level={d[3]}",
                8 or 9 => $"Begin0/Commit0 proc={BitConverter.ToUInt16(d, 1)} level3=0x{d[3]:X} trx=0x{BitConverter.ToUInt32(d, 4):X}",
                11 or 12 or 13 => $"Macro dbtime={BitConverter.ToUInt64(d, 3)}",
                17 or 23 or 1 or 2 => "",
                62 => $"Split2 pgnoNew={BitConverter.ToUInt32(d, 0x20)} pgnoRight={BitConverter.ToUInt32(d, 0x24)} rightBefore={BitConverter.ToUInt64(d, 0x28)} pgnoParent={BitConverter.ToUInt32(d, 0x30)} parentBefore={BitConverter.ToUInt64(d, 0x34)} fdp={BitConverter.ToUInt32(d, 0x3C)} objid={BitConverter.ToUInt32(d, 0x40)} splittype={d[0x44]} splitoper={d[0x45]} ilineOper={BitConverter.ToUInt16(d, 0x46)} ilineSplit={BitConverter.ToUInt16(d, 0x48)} clines={BitConverter.ToUInt16(d, 0x4A)} fNew=0x{BitConverter.ToUInt32(d, 0x4C):X} fSplit=0x{BitConverter.ToUInt32(d, 0x50):X} uncFreeSrc={BitConverter.ToInt16(d, 0x54)} uncFreeDst={BitConverter.ToInt16(d, 0x56)} ilinePfxSplit={BitConverter.ToInt32(d, 0x58)} ilinePfxNew={BitConverter.ToInt32(d, 0x5C)} cbPfxOld={BitConverter.ToUInt16(d, 0x60)} cbPfxNew={BitConverter.ToUInt16(d, 0x62)} cbKeyParent={BitConverter.ToUInt16(d, 0x64)} flags=0x{BitConverter.ToUInt32(d, 0x66):X} cbPreimage={BitConverter.ToUInt32(d, 0x6A)} len={d.Length}",
                63 => $"Merge2 pgnoRight={BitConverter.ToUInt32(d, 0x20)} rightBefore={BitConverter.ToUInt64(d, 0x24)} pgnoLeft={BitConverter.ToUInt32(d, 0x2C)} leftBefore={BitConverter.ToUInt64(d, 0x30)} pgnoParent={BitConverter.ToUInt32(d, 0x38)} parentBefore={BitConverter.ToUInt64(d, 0x3C)} fdp={BitConverter.ToUInt32(d, 0x44)} objid={BitConverter.ToUInt32(d, 0x48)} cbSizeTotal={BitConverter.ToUInt16(d, 0x4C)} cbSizeMaxTotal={BitConverter.ToUInt16(d, 0x4E)} cbUncFreeDest={BitConverter.ToUInt16(d, 0x50)} ilineMerge={BitConverter.ToUInt16(d, 0x52)} mflags=0x{d[0x54]:X} mergetype={d[0x55]} cbKeyParentSep={BitConverter.ToUInt16(d, 0x56)} newFlags=0x{BitConverter.ToUInt32(d, 0x58):X} cbPreimage={BitConverter.ToUInt32(d, 0x5C)} pgno={BitConverter.ToUInt32(d, 4)} dbtime={BitConverter.ToUInt64(d, 8)} before={BitConverter.ToUInt64(d, 16)} lvl={d[28]} len={d.Length} expLen={96 + BitConverter.ToUInt16(d, 0x56) + BitConverter.ToUInt32(d, 0x5C)}",
                29 => $"Insert proc={BitConverter.ToUInt16(d, 1)} pgno={BitConverter.ToUInt32(d, 4)} dbtime={BitConverter.ToUInt64(d, 8)} before={BitConverter.ToUInt64(d, 16)} iline={BitConverter.ToUInt16(d, 29)} cbSuffix={BitConverter.ToUInt16(d, 0x2C)} cbPrefix={BitConverter.ToUInt16(d, 0x2E)} cbData={BitConverter.ToUInt16(d, 0x30)} flags=0x{d[31]:X} len={d.Length}",
                95 => $"NewPage procid={BitConverter.ToUInt16(d, 1)} pgno={BitConverter.ToUInt32(d, 4)} objid={BitConverter.ToUInt32(d, 8)} dbtime={BitConverter.ToUInt64(d, 12)}",
                _ when d.Length >= 32 && d[0] is not (67 or 68 or 76 or 77 or 71) => $"proc={BitConverter.ToUInt16(d, 1)} pgno={BitConverter.ToUInt32(d, 4)} dbtime={BitConverter.ToUInt64(d, 8)} before={BitConverter.ToUInt64(d, 16)} trx=0x{BitConverter.ToUInt32(d, 24):X} lvl={d[28]} iline={BitConverter.ToUInt16(d, 29)} flags=0x{d[31]:X}",
                _ => $"len={d.Length}",
            };
            Console.WriteLine($"{rec.Pos} lrtyp={d[0],3} {text}");
            if (++n >= max)
            {
                break;
            }
        }

        return 0;
    }

    /// <summary>Phase 2 survey: checkpoint, generation range, and record counts per lrtyp from the redo start.</summary>
    internal static int LogStat(string edbPath)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(edbPath))!;
        string chk = Directory.GetFiles(dir, "*.chk").Single();
        string baseName = Path.GetFileNameWithoutExtension(chk);
        var cp = ReplayHeader.ReadCheckpoint(chk, out int cpCopy);
        var (gmin, gmax, dbstate) = ReplayHeader.ReadDbHeaderGenerations(edbPath);
        var diag = new CounterLog();
        var log = LogStream.Open(dir, baseName, logger: diag.CreateLogger<LogStream>());
        Console.WriteLine($"checkpoint copy {cpCopy}: lgposCheckpoint {cp.LgposCheckpoint}, fVersion 0x{(byte)cp.Version:X}, lgposDbConsistency {cp.LgposDbConsistency}");
        Console.WriteLine($"db header: dbstate {(uint)dbstate}, lGenMinRequired {gmin}, lGenMaxRequired {gmax}");
        Console.WriteLine($"generations present: {string.Join(",", log.Generations.Keys)}");
        var counts = new SortedDictionary<LrType, long>();
        long total = 0;
        try
        {
            foreach (var rec in log.ReadFrom(cp.LgposCheckpoint, gmax))
            {
                counts[rec.Type] = counts.GetValueOrDefault(rec.Type) + 1;
                total++;
            }
        }
        catch (EseCorruptException ex)
        {
            Console.WriteLine($"ERROR after {total} records: {ex.Message}");
        }

        Console.WriteLine($"records from redo start: {total}");
        foreach (var (type, n) in counts)
        {
            Console.WriteLine($"  lrtyp {(byte)type,3}  {n,8}");
        }

        foreach (var kv in diag.Counters.Where(kv => kv.Key.StartsWith("log.", StringComparison.Ordinal)))
        {
            Console.WriteLine($"  {kv.Value,8}  {kv.Key}");
        }

        return 0;
    }

    /// <summary>
    /// Reads every record of every generation in a log directory (sector checksums, generation chaining, record sizes) and
    /// prints the count per lrtyp with its replay class. No database is needed.
    /// </summary>
    internal static int LogScan(string dir, string baseName)
    {
        var diag = new CounterLog();
        var log = LogStream.Open(dir, baseName, logger: diag.CreateLogger<LogStream>());
        int first = log.Generations.Keys.Min(), last = log.Generations.Keys.Max();
        if (!log.TryGetHeader(first, out LogFileHeader? firstHeader))
        {
            throw new EseCorruptException($"generation {first} has no header");
        }

        Console.WriteLine($"generations present: {first}..{last} ({log.Generations.Count} files), version ({firstHeader.Major}, {firstHeader.Minor}, {firstHeader.UpdateMajor}, {firstHeader.UpdateMinor})");
        var counts = new SortedDictionary<LrType, long>();
        long total = 0;
        int rc = 0;
        try
        {
            foreach (var rec in log.ReadFrom(new LgPos(first, 0, 0), last))
            {
                counts[rec.Type] = counts.GetValueOrDefault(rec.Type) + 1;
                total++;
            }
        }
        catch (EseException ex)
        {
            Console.WriteLine($"ERROR after {total} records: {ex.GetType().Name}: {ex.Message}");
            rc = 1;
        }

        Console.WriteLine($"records: {total}");
        foreach (var (type, n) in counts)
        {
            var (cls, reason) = LogRecordTable.Classify(type);
            Console.WriteLine($"  lrtyp {(byte)type,3}  {n,8}  {cls}  {reason}");
        }

        foreach (var kv in diag.Counters.Where(kv => kv.Key.StartsWith("log.", StringComparison.Ordinal)))
        {
            Console.WriteLine($"  {kv.Value,8}  {kv.Key}");
        }

        return rc;
    }

    /// <summary>Counters written by the log and replay code (as opposed to the page and record readers).</summary>
    internal static bool IsLogCounter(string key) =>
        key.StartsWith("log.", StringComparison.Ordinal) || key.StartsWith("replay", StringComparison.Ordinal) || key.StartsWith("checkpoint", StringComparison.Ordinal);

    internal static bool JsonEq(JsonElement e, JsonElement a)
    {
        // expected.json writes UnsignedLongLong as a decimal string (SPEC_GAPS.md, expected-writer note): compare the digits.
        if (e.ValueKind == JsonValueKind.String && a.ValueKind == JsonValueKind.Number)
        {
            return e.GetString() == a.GetRawText();
        }

        // Legacy expected DateTime (ISO text, whole milliseconds because the old generator used an API that rounds an OLE date to 1 ms)
        // against the actual {"bits","iso"}: the millisecond rendering is derived from the actual BITS (never from the informational
        // "iso" text), so a wrong bit pattern cannot hide behind an untouched iso string. The legacy form cannot see differences below
        // 1 ms; every engine-written review_* expected.json carries the bits and is compared exactly.
        if (e.ValueKind == JsonValueKind.String && a.ValueKind == JsonValueKind.Object && a.TryGetProperty("bits", out var legacyBits))
        {
            _legacyIsoCells++;
            if (legacyBits.GetString() is not { Length: 16 } hex
                || !ulong.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong raw)
                || !new EseDateTime(raw).TryGetTicks(out long ticks))
            {
                return false;
            }

            long ms = (ticks + 5000) / 10000 * 10000;
            if (ms > DateTime.MaxValue.Ticks)
            {
                return false;
            }

            return string.Equals(new DateTime(ms, DateTimeKind.Unspecified).ToString("yyyy-MM-ddTHH:mm:ss.fffffff", CultureInfo.InvariantCulture), e.GetString(), StringComparison.Ordinal);
        }

        if (e.ValueKind != a.ValueKind)
        {
            return false;
        }

        switch (e.ValueKind)
        {
            case JsonValueKind.Null:
                return true;
            case JsonValueKind.True:
            case JsonValueKind.False:
                return true;
            case JsonValueKind.String:
                return string.Equals(e.GetString(), a.GetString(), StringComparison.Ordinal);
            case JsonValueKind.Number:
                if (e.TryGetInt64(out long el) && a.TryGetInt64(out long al))
                {
                    return el == al;
                }

                if (e.TryGetUInt64(out ulong eu) && a.TryGetUInt64(out ulong au))
                {
                    return eu == au;
                }

                return BitConverter.DoubleToUInt64Bits(e.GetDouble()) == BitConverter.DoubleToUInt64Bits(a.GetDouble());
            case JsonValueKind.Array:
            {
                var ea = e.EnumerateArray().ToArray();
                var aa = a.EnumerateArray().ToArray();
                if (ea.Length != aa.Length)
                {
                    return false;
                }

                for (int i = 0; i < ea.Length; i++)
                {
                    if (!JsonEq(ea[i], aa[i]))
                    {
                        return false;
                    }
                }

                return true;
            }
            case JsonValueKind.Object:
            {
                // Typed cells: {"bits"} (DateTime, non-finite or negative-zero floats; "iso" is informational and ignored),
                // {"utf16le"} (ill-formed text), {"cp","hex"} (non-round-trippable code page text), and schema segment objects.
                if (e.TryGetProperty("bits", out var eb))
                {
                    return a.TryGetProperty("bits", out var ab)
                           && string.Equals(eb.GetString(), ab.GetString(), StringComparison.OrdinalIgnoreCase);
                }

                var ep = e.EnumerateObject().ToDictionary(p => p.Name, p => p.Value);
                var ap = a.EnumerateObject().ToDictionary(p => p.Name, p => p.Value);
                if (ep.Count != ap.Count)
                {
                    return false;
                }

                foreach (var (k, v) in ep)
                {
                    if (!ap.TryGetValue(k, out var av) || !JsonEq(v, av))
                    {
                        return false;
                    }
                }

                return true;
            }
            default:
                return e.GetRawText() == a.GetRawText();
        }
    }
}

/// <summary>Optional per-case settings next to a regression sample (regress.json).</summary>
internal sealed class RegressSidecar
{
    /// <summary>Open with EseOpenOptions.CorrectSingleBitErrors.</summary>
    public bool CorrectSingleBitErrors { get; set; }

    /// <summary>When set the case passes only if the open or read fails with this exception type name (the real engine refuses the file too).</summary>
    public string? ExpectError { get; set; }

    /// <summary>When set, a second run with default options must fail with this exception type name.</summary>
    public string? DefaultMustFail { get; set; }

    /// <summary>When set, the number of in-memory corrections the run must report.</summary>
    public int? ExpectCorrections { get; set; }

    /// <summary>Open with EseOpenOptions.AllowShadowCatalogFallback.</summary>
    public bool AllowShadowCatalogFallback { get; set; }

    /// <summary>When set, whether the run must report that the catalog was read from the shadow copy.</summary>
    public bool? ExpectShadow { get; set; }

    /// <summary>Free text (what the engine did, why this case exists).</summary>
    public string? Note { get; set; }

    public EseOpenOptions? ToOptions() => CorrectSingleBitErrors || AllowShadowCatalogFallback
        ? new EseOpenOptions { CorrectSingleBitErrors = CorrectSingleBitErrors, AllowShadowCatalogFallback = AllowShadowCatalogFallback }
        : null;

    public static RegressSidecar Load(string path)
    {
        if (!File.Exists(path))
        {
            return new RegressSidecar();
        }

        return System.Text.Json.JsonSerializer.Deserialize<RegressSidecar>(File.ReadAllText(path),
                   SidecarOptions)
               ?? new RegressSidecar();
    }

    internal static readonly System.Text.Json.JsonSerializerOptions SidecarOptions = new() { PropertyNameCaseInsensitive = true };
}