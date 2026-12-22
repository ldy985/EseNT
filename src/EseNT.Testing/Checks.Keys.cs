using EseNT.Core;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using EseNT.Core.Keys;
using EseNT.Core.Schema;
using EseNT.Core.Storage;
using EseNT.Core.Values;

namespace EseNT.Testing;

internal static partial class Checks
{
    /// <summary>
    /// keytest &lt;edb&gt;: checks key building, seeks, index reading and typed access against a full scan of every table
    /// (system tables included). The stored keys were written by the engine, so they are the reference.
    /// Per table: every row's primary key is rebuilt from its values (where <see cref="EseKey.CanMake"/>); sampled rows are
    /// found again by key (FindRow, FindRowByValues, StartKey) and read through the typed accessors. Per secondary index:
    /// all entries are walked in order, rows read in index order must each match the scanned row, the count must match
    /// ReadIndex, every index key is rebuilt from the row's values (indexes without Unicode or multi-valued segments), and
    /// sampled prefix reads must return exactly the entries with that first value.
    /// </summary>
    internal static int KeyTest(string path, string? sortTablePath = null)
    {
        using EseContext context = EseContext.FromDatabasePath(path);
        if (sortTablePath is not null)
        {
            using FileStream nls = File.OpenRead(sortTablePath);
            context.AddSortTable(nls);
        }

        using var db = EseDatabase.Open(context);
        var notBuilt = new SortedDictionary<string, long>(StringComparer.Ordinal);

        long tables = 0, rows = 0, pkBuilt = 0, lookups = 0, typed = 0, indexes = 0, entries = 0, ixBuilt = 0, ixNotBuildable = 0, prefixReads = 0, bad = 0;
        long atKeyMost = 0, deferredTyped = 0;
        var segmentTypes = new SortedDictionary<string, long>(StringComparer.Ordinal);
        var keyMismatches = new SortedDictionary<string, long>(StringComparer.Ordinal);
        void Cover(TableDef t, IndexDef ix, byte[] key)
        {
            atKeyMost += key.Length >= ix.KeyMost ? 1 : 0;
            foreach (IndexSegment s in ix.Segments)
            {
                ColumnDef c = Column(t, s.ColumnId);
                string kind = $"{c.Coltyp}{(c.Coltyp is JetColtyp.Text or JetColtyp.LongText ? "/" + (int)c.CodePage : "")}{(c.IsFixed ? "" : c.IsVariable ? "(var)" : "(tagged)")}{(s.Ascending ? "" : " desc")}";
                segmentTypes[kind] = segmentTypes.GetValueOrDefault(kind) + 1;
            }
        }

        var problems = new List<string>();
        void Bad(string what)
        {
            bad++;
            if (problems.Count < 15)
            {
                problems.Add(what);
            }
        }

        foreach (TableDef table in db.Tables.Where(t => !t.ObjectFlags.HasFlag(ObjectFlags.TableTemplate) && !t.IsEse97Derived))
        {
            tables++;
            IndexDef? pk = table.PrimaryIndex;
            bool pkBuildable = pk is not null && db.CanMakeKey(table, pk);
            long n = 0;
            byte[]? previous = null;
            foreach (Row row in db.ReadRows(table, EseReadOptions.Materialized))
            {
                n++;
                rows++;
                if (pkBuildable)
                {
                    pkBuilt++;
                    Cover(table, pk!, row.Key);
                    if (!db.MakeKey(table, pk!, KeyValues(table, pk!, row)).AsSpan().SequenceEqual(row.Key))
                    {
                        // Key bytes are row data: shown only on request (ESEDUMP_KEYTEST_HEX=1), never by default.
                        string hex = Environment.GetEnvironmentVariable("ESEDUMP_KEYTEST_HEX") == "1"
                            ? $": built {Convert.ToHexString(db.MakeKey(table, pk!, KeyValues(table, pk!, row)))}, stored {Convert.ToHexString(row.Key)}"
                            : "";
                        Bad($"{table.Name}: primary key built from the values differs from the stored key (row {n}){hex}");
                    }
                }

                if (n <= 50 || n % 211 == 0)
                {
                    lookups++;
                    if (!db.TryFindRow(table, row.Key, out Row f, EseReadOptions.Materialized) || !ValueEquals(f.Values, row.Values))
                    {
                        Bad($"{table.Name}: FindRow by stored key does not return the row (row {n})");
                    }

                    if (pkBuildable && row.Key.Length < pk!.KeyMost
                        && (!db.TryFindRowByValues(table, out Row g, KeyValues(table, pk, row)) || !g.Key.AsSpan().SequenceEqual(row.Key)))
                    {
                        Bad($"{table.Name}: FindRowByValues does not return the row (row {n})");
                    }

                    // A scan started at this key must begin with this row; one started just after the previous key too.
                    Row first = db.ReadRows(table, new EseReadOptions { StartKey = row.Key, Columns = [] }).First();
                    Row next = previous is null ? first : db.ReadRows(table, new EseReadOptions { StartKey = [.. previous, 0], Columns = [] }).First();
                    if (!first.Key.AsSpan().SequenceEqual(row.Key) || !next.Key.AsSpan().SequenceEqual(row.Key))
                    {
                        Bad($"{table.Name}: a scan with StartKey does not start at the row (row {n})");
                    }

                    typed += TypedAccess(table, row, row.Values, Bad);

                    // The same row as the library returns it by default (long values deferred), and through a projection.
                    if (db.TryFindRow(table, row.Key, out Row lazy))
                    {
                        deferredTyped += lazy.Values.Count(v => v is EseLongValue || (v is object?[] many && many.Any(x => x is EseLongValue)));
                        typed += TypedAccess(table, lazy, row.Values, Bad);
                    }

                    if (table.Columns.Count > 1)
                    {
                        ColumnDef last = table.Columns[^1];
                        if (!db.TryFindRow(table, row.Key, out Row o, EseReadOptions.Materialized with { Columns = [last] })
                            || o.Values.Length != 1 || !ValueEquals(o.Values[0], row.Values[^1])
                            || (table.GetOrdinal(last.Name) == table.Columns.Count - 1 && !ValueEquals(o[last.Name], row.Values[^1]))
                            || o.TryGetOrdinal(table.Columns[0].Name, out _) != (table.Columns[0].Name.Equals(last.Name, StringComparison.OrdinalIgnoreCase)))
                        {
                            Bad($"{table.Name}: a projected FindRow differs from the row (row {n})");
                        }
                    }
                }

                previous = row.Key;
            }

            foreach (IndexDef index in table.Indexes.Where(i => !i.Fidb.HasFlag(IdbFlags.Primary)))
            {
                indexes++;
                string? why = EseKey.Obstacle(table, index, db.SortTable) ?? (index.Fidb.HasFlag(IdbFlags.Multivalued) ? "multi-valued (the test rebuilds single values only)" : null);
                bool buildable = why is null;
                ixNotBuildable += buildable ? 0 : 1;
                if (why is not null)
                {
                    why = System.Text.RegularExpressions.Regex.Replace(why, "Unicode text keys are Windows sort keys.*", "Unicode text, no sorting weight table given");
                    notBuilt[why] = notBuilt.GetValueOrDefault(why) + 1;
                }

                long count = 0;
                foreach (IndexEntry e in db.ReadIndex(table, index))
                {
                    count++;
                }

                entries += count;
                long viaRows = 0;
                var sampled = new List<(byte[] Prefix, byte[] Bookmark)>();
                foreach (Row row in db.ReadRows(table, new EseReadOptions { Index = index, LongValues = EseLongValueMode.Materialize }))
                {
                    viaRows++;
                    if (row.IndexKey is null)
                    {
                        Bad($"{table.Name}.{index.Name}: a row read in index order has no IndexKey");
                        continue;
                    }

                    if (!buildable)
                    {
                        continue;
                    }

                    ixBuilt++;
                    Cover(table, index, row.IndexKey);
                    object?[] values = KeyValues(table, index, row);
                    if (!db.MakeKey(table, index, values).AsSpan().SequenceEqual(row.IndexKey))
                    {
                        string where = $"{table.Name}.{index.Name}";
                        keyMismatches[where] = keyMismatches.GetValueOrDefault(where) + 1;
                        string hex = Environment.GetEnvironmentVariable("ESEDUMP_KEYTEST_HEX") == "1"
                            ? $": built {Convert.ToHexString(db.MakeKey(table, index, values))}, stored {Convert.ToHexString(row.IndexKey)}, values {string.Join(" | ", values.Select(v => v is string s ? string.Join(' ', s.Select(ch => ((int)ch).ToString("X4", System.Globalization.CultureInfo.InvariantCulture))) : v?.ToString()))}"
                            : "";
                        Bad($"{where}: index key built from the row's values differs from the stored key (entry {viaRows}){hex}");
                    }

                    if ((viaRows <= 20 || viaRows % 997 == 0) && sampled.Count < 40)
                    {
                        byte[] prefix = db.MakeKey(table, index, values[0]);
                        if (prefix.Length < index.KeyMost && prefix.Length < index.VarSegMac)
                        {
                            sampled.Add((prefix, row.Key));
                        }
                    }
                }

                // Prefix, range and start reads for the sampled first-segment values, against one pass over the whole index.
                if (sampled.Count > 0)
                {
                    long[] expected = new long[sampled.Count];
                    foreach (IndexEntry e in db.ReadIndex(table, index))
                    {
                        for (int k = 0; k < sampled.Count; k++)
                        {
                            expected[k] += e.Key.AsSpan().StartsWith(sampled[k].Prefix) ? 1 : 0;
                        }
                    }

                    for (int k = 0; k < sampled.Count; k++)
                    {
                        prefixReads++;
                        (byte[] prefix, byte[] bookmark) = sampled[k];
                        var byPrefix = db.ReadIndex(table, index, keyPrefix: prefix).ToList();
                        long byRange = db.ReadIndex(table, index, startKey: prefix, endKey: prefix).LongCount();
                        long byRows = db.ReadRows(table, new EseReadOptions { Index = index, KeyPrefix = prefix, StartKey = [0], Columns = [] }).LongCount();
                        if (byPrefix.Count != expected[k] || byRange != expected[k] || byRows != expected[k]
                            || !byPrefix.Any(e => e.Bookmark.AsSpan().SequenceEqual(bookmark)))
                        {
                            Bad($"{table.Name}.{index.Name}: prefix read {byPrefix.Count}, range read {byRange}, row read {byRows} entries; the index holds {expected[k]}");
                        }
                    }
                }

                if (viaRows != count)
                {
                    Bad($"{table.Name}.{index.Name}: {viaRows} rows in index order, {count} index entries");
                }

                if (!index.IsConditional && !index.HasTuples && !index.Fidb.HasFlag(IdbFlags.Multivalued)
                    && (index.Fidb & (IdbFlags.AllowAllNulls | IdbFlags.AllowFirstNull | IdbFlags.AllowSomeNulls))
                        == (IdbFlags.AllowAllNulls | IdbFlags.AllowFirstNull | IdbFlags.AllowSomeNulls)
                    && count != n)
                {
                    Bad($"{table.Name}.{index.Name}: {count} index entries for {n} rows (the index leaves no row out)");
                }
            }
        }

        foreach (var m in notBuilt)
        {
            Console.WriteLine($"  indexes with keys not rebuilt: {m.Value}: {m.Key}");
        }

        foreach (var m in keyMismatches)
        {
            Console.WriteLine($"  index key mismatches {m.Key}: {m.Value}");
        }

        Console.WriteLine($"keytest: tables {tables}, rows {rows}, primary keys rebuilt {pkBuilt}, lookups {lookups}, typed reads {typed}, " +
            $"secondary indexes {indexes} ({ixNotBuildable} with keys not rebuilt), index entries {entries}, index keys rebuilt {ixBuilt}, prefix reads {prefixReads}, mismatches {bad}");
        Console.WriteLine($"  key segments rebuilt, by type: {string.Join(", ", segmentTypes.Select(p => $"{p.Key} {p.Value}"))}");
        Console.WriteLine($"  keys at KeyMost (cut or exactly full) {atKeyMost}; deferred long values read through typed access {deferredTyped}");
        foreach (string p in problems)
        {
            Console.WriteLine("  " + p);
        }

        return bad == 0 ? 0 : 1;
    }
}