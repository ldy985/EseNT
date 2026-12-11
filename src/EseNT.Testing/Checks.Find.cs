using System.Globalization;
using System.Text;
using System.Text.Json;
using EseNT.Cli;
using EseNT.Core;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using EseNT.Core.Keys;
using EseNT.Core.Log;
using EseNT.Core.Records;
using EseNT.Core.Redo;
using EseNT.Core.Schema;
using EseNT.Core.Storage;
using EseNT.Core.Values;
using static EseNT.Cli.Program;

namespace EseNT.Testing;

internal static partial class Checks
{
    /// <summary>
    /// findtest &lt;edb&gt; [SortDefault.nls]: FindRows against a full scan. For every column of every table, values taken
    /// from rows spread over the table (and NULL) are looked up; the rows returned must be exactly the rows a scan finds
    /// with the same value. Reports how many lookups used an index.
    /// </summary>
    internal static int FindTest(string path, string? sortTablePath)
    {
        using var db = EseDatabase.Open(path);
        if (sortTablePath is not null)
        {
            db.SortTable = EseSortTable.Load(sortTablePath);
        }

        long tables = 0, columns = 0, lookups = 0, byIndex = 0, byScan = 0, rowsFound = 0, bad = 0, collation = 0, collationMore = 0;
        var messages = new List<string>();
        void Bad(string m)
        {
            bad++;
            if (messages.Count < 15)
            {
                messages.Add(m);
            }
        }

        foreach (TableDef table in db.Tables.Where(t => !t.ObjectFlags.HasFlag(ObjectFlags.TableTemplate) && !t.IsEse97Derived))
        {
            tables++;
            List<Row> all = [.. db.ReadRows(table, EseReadOptions.Materialized)];
            if (all.Count == 0)
            {
                continue;
            }

            for (int c = 0; c < table.Columns.Count; c++)
            {
                ColumnDef column = table.Columns[c];
                columns++;
                var probes = new List<object?> { null };
                int step = Math.Max(1, all.Count / 6);
                for (int r = 0; r < all.Count && probes.Count < 8; r += step)
                {
                    object? v = all[r].Values[c];
                    // Of a multi-valued cell alternately the first and the last value.
                    v = v is object?[] many ? (probes.Count % 2 == 0 ? many.LastOrDefault(x => x is not null) : many.FirstOrDefault(x => x is not null)) : v;
                    if (v is not null && !(v is byte[] { Length: > 4000 }) && !(v is string { Length: > 2000 }))
                    {
                        probes.Add(v);
                    }
                }

                foreach (object? probe in probes)
                {
                    bool indexed = db.TryFindIndexFor(table, column, out _, forNull: probe is null);
                    var expected = new SortedSet<string>(all.Where(r => Matches(r.Values[c], probe)).Select(r => Convert.ToHexString(r.Key)), StringComparer.Ordinal);
                    List<Row> got;
                    try
                    {
                        got = [.. db.FindRows(table, column, probe, new EseReadOptions { Columns = [] })];
                    }
                    catch (EseUnsupportedException ex)
                    {
                        Bad($"{table.Name}.{column.Name}: FindRows refused: {ex.Message}");
                        continue;
                    }

                    lookups++;
                    byIndex += indexed ? 1 : 0;
                    byScan += indexed ? 0 : 1;
                    rowsFound += got.Count;
                    var gotKeys = new SortedSet<string>(got.Select(r => Convert.ToHexString(r.Key)), StringComparer.Ordinal);
                    if (got.Count != gotKeys.Count || !gotKeys.SetEquals(expected))
                    {
                        Bad($"{table.Name}.{column.Name} ({column.Coltyp}, {(indexed ? "index" : "scan")}): FindRows returned {got.Count} rows ({gotKeys.Count} distinct), a scan finds {expected.Count}");
                    }

                    if (indexed)
                    {
                        // As the index compares: never fewer rows than the exact match.
                        var loose = new SortedSet<string>(db.FindRows(table, column, probe, new EseReadOptions { Columns = [] }, exact: false).Select(r => Convert.ToHexString(r.Key)), StringComparer.Ordinal);
                        collation++;
                        collationMore += loose.Count > expected.Count ? 1 : 0;
                        if (!loose.IsSupersetOf(expected))
                        {
                            Bad($"{table.Name}.{column.Name}: the index-collation match misses rows of the exact match");
                        }
                    }
                }
            }
        }

        Console.WriteLine($"findtest: tables {tables}, columns {columns}, lookups {lookups} (by index {byIndex}, by scan {byScan}), rows found {rowsFound}, " +
            $"index-collation lookups {collation} ({collationMore} with more rows than the exact match), mismatches {bad}");
        messages.ForEach(m => Console.WriteLine("  " + m));
        return bad == 0 ? 0 : 1;

        static bool Matches(object? stored, object? wanted) => stored is object?[] many
            ? wanted is not null && many.Any(v => Matches(v, wanted))
            : (stored, wanted) switch
            {
                (float a, float b) => BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b),
                (double a, double b) => BitConverter.DoubleToInt64Bits(a) == BitConverter.DoubleToInt64Bits(b),
                (EseRawText a, EseRawText b) => a.Bytes.AsSpan().SequenceEqual(b.Bytes),
                _ => ValueEquals(stored, wanted),
            };
    }

    /// <summary>
    /// projtest &lt;edb&gt;: for every user table, reads the rows three ways and compares them with the full eager read: only
    /// the odd-numbered columns in reverse order; only the first column; all columns with deferred long values.
    /// </summary>
    internal static int ProjTest(string path)
    {
        using var db = EseDatabase.Open(path);
        long rows = 0, cells = 0, bad = 0, deferred = 0, lvs = 0, multiChunk = 0;
        var rng = new Random(20261208);
        foreach (var table in db.UserTables)
        {
            if (table.Columns.Count == 0)
            {
                continue;
            }

            List<ColumnDef> odd = [.. table.Columns.Where((_, i) => i % 2 == 1).Reverse()];
            List<ColumnDef> first = [table.Columns[0]];
            using var full = db.ReadRows(table, EseReadOptions.Materialized).GetEnumerator();
            using var a = db.ReadRows(table, new EseReadOptions { Columns = odd, LongValues = EseLongValueMode.Deferred }).GetEnumerator();
            using var b = db.ReadRows(table, EseReadOptions.Materialized with { Columns = first }).GetEnumerator();
            using var c = db.ReadRows(table).GetEnumerator();
            while (full.MoveNext())
            {
                rows++;
                if (!a.MoveNext() || !b.MoveNext() || !c.MoveNext())
                {
                    bad++;
                    break;
                }

                var f = full.Current;
                if (!f.Key.AsSpan().SequenceEqual(a.Current.Key) || a.Current.Values.Length != odd.Count || b.Current.Values.Length != 1)
                {
                    bad++;
                    continue;
                }

                for (int i = 0; i < odd.Count; i++)
                {
                    cells++;
                    object? v = a.Current.Values[i];
                    deferred += v is EseLongValue ? 1 : 0;
                    bad += ValueEquals(v is EseLongValue lv ? lv.GetValue() : Materialize(v), f.Values[table.Columns.IndexOf(odd[i])]) ? 0 : 1;
                }

                cells++;
                bad += ValueEquals(b.Current.Values[0], f.Values[0]) ? 0 : 1;
                for (int i = 0; i < table.Columns.Count; i++)
                {
                    cells++;
                    bad += ValueEquals(Materialize(c.Current.Values[i]), f.Values[i]) ? 0 : 1;
                    bad += RandomReads(c.Current.Values[i], rng, db.ChunkSize(table), ref lvs, ref multiChunk);
                }
            }

            bad += a.MoveNext() || b.MoveNext() || c.MoveNext() ? 1 : 0;
        }

        Console.WriteLine($"projtest: rows {rows}, cells compared {cells}, deferred long values {lvs} ({multiChunk} multi-chunk, {lvs * 24} random reads), in the projection {deferred}, mismatches {bad}");
        return bad == 0 ? 0 : 1;
    }
}