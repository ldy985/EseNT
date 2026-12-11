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
}