using System.Globalization;
using System.Text;
using System.Text.Json;
using EseNT.Core;
using EseNT.Core.BTree;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using EseNT.Core.Log;
using EseNT.Core.Pages;
using EseNT.Core.Records;
using EseNT.Core.Redo;
using EseNT.Core.Schema;
using EseNT.Core.Storage;
using EseNT.Core.Values;
using Microsoft.Extensions.Logging;

namespace EseNT.Cli;

internal static partial class Program
{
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