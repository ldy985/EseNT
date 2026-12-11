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
}
