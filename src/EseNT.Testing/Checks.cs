using System.Globalization;
using System.Text;
using System.Text.Json;
using EseNT.Cli;
using EseNT.Core;
using EseNT.Core.Exceptions;
using EseNT.Core.Keys;
using EseNT.Core.Log;
using EseNT.Core.Records;
using EseNT.Core.Redo;
using EseNT.Core.Schema;
using EseNT.Core.Storage;
using static EseNT.Cli.Program;

namespace EseNT.Testing;

/// <summary>
/// The whole-database checks: each reads one database (or one corpus) every way the library offers and counts what does
/// not agree. They print a summary line with counts only (never cell contents) and return 0 when nothing differs.
/// </summary>
internal static class Checks
{
    /// <summary>
    /// <see cref="Regress"/> with the rows read as the library does by default (<paramref name="lazy"/>: deferred long
    /// values pulled through their streams) and the files handed over as plain streams (<paramref name="streams"/>).
    /// </summary>
    internal static int RegressWith(bool lazy, bool streams, string root, string outDir) =>
        WithModes(lazy, streams, () => Regress(Mode.Auto, root, outDir));

    /// <summary><see cref="Fuzz.Run"/>, optionally with deferred long values.</summary>
    internal static int FuzzWith(bool lazy, string root, int seconds, int seed, string outDir) =>
        WithModes(lazy, streams: false, () => Fuzz.Run(root, seconds, seed, outDir));

    private static int WithModes(bool lazy, bool streams, Func<int> check)
    {
        (bool wasLazy, bool wasStreams) = (_lazy, _useStreams);
        (_lazy, _useStreams) = (lazy, streams);
        try
        {
            return check();
        }
        finally
        {
            (_lazy, _useStreams) = (wasLazy, wasStreams);
        }
    }

    /// <summary>
    /// Random access check of every deferred long value in <paramref name="v"/>: 24 reads at random offsets and lengths
    /// (backward and forward, across chunk boundaries, past the end) on one stream, each compared with the same slice of
    /// <see cref="EseLongValue.ToArray"/>. Returns the number of reads that differ.
    /// </summary>
    internal static int RandomReads(object? v, Random rng, uint chunkSize, ref long values, ref long multiChunk)
    {
        if (v is object?[] arr)
        {
            int sum = 0;
            foreach (object? item in arr)
            {
                sum += RandomReads(item, rng, chunkSize, ref values, ref multiChunk);
            }

            return sum;
        }

        if (v is not EseLongValue lv)
        {
            return 0;
        }

        values++;
        multiChunk += lv.Size > chunkSize ? 1 : 0;
        byte[] whole = lv.ToArray();
        using Stream s = lv.OpenRead();
        int bad = 0;
        for (int k = 0; k < 24; k++)
        {
            // Offsets up to 20 bytes past the end; every third read starts just before a chunk boundary.
            long off = rng.NextInt64(whole.Length + 20L);
            if (k % 3 == 0 && whole.Length > chunkSize)
            {
                off = Math.Max(0, (rng.NextInt64(whole.Length / chunkSize) + 1) * chunkSize - rng.Next(1, 9));
            }

            byte[] buf = new byte[rng.Next(1, (int)Math.Min(3 * (long)chunkSize, 100_000))];
            s.Seek(off, SeekOrigin.Begin);
            int got = s.ReadAtLeast(buf, buf.Length, throwOnEndOfStream: false);
            int want = (int)Math.Clamp(whole.Length - off, 0, buf.Length);
            bad += got == want && buf.AsSpan(0, got).SequenceEqual(whole.AsSpan((int)Math.Min(off, whole.Length), want)) ? 0 : 1;
        }

        return bad;
    }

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
    /// sortkeyfuzz &lt;SortDefault.nls&gt; &lt;oracle.jsonl&gt; &lt;seconds&gt; [seed]: damaged copies of the weight table (the table is
    /// caller-supplied input). Loading and key building may only fail with InvalidDataException or EseUnsupportedException,
    /// and must not hang.
    /// </summary>
    internal static int SortKeyFuzz(string tablePath, string oraclePath, int seconds, int seed)
    {
        byte[] original = File.ReadAllBytes(tablePath);
        EseSortTable good = EseSortTable.Load(original);
        var texts = new List<char[]>();
        foreach (string line in File.ReadLines(oraclePath).Skip(1))
        {
            using JsonDocument doc = JsonDocument.Parse(line);
            texts.Add([.. doc.RootElement.GetProperty("s").EnumerateArray().Select(e => (char)e.GetUInt16())]);
        }

        Guid[] ids = [.. good.SortIds];
        int info = BitConverter.ToInt32(original, 12);
        var rng = new Random(seed);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        long cases = 0, loadRefused = 0, keys = 0, keyRefused = 0, failures = 0;
        double slowest = 0;
        while (watch.Elapsed.TotalSeconds < seconds)
        {
            cases++;
            byte[] data = (byte[])original.Clone();
            int edits = rng.Next(1, 6);
            for (int e = 0; e < edits; e++)
            {
                // The header, the sort id and compression tables (after 'info'), or anywhere in the weights.
                int at = rng.Next(3) switch { 0 => rng.Next(16), 1 => info + rng.Next(Math.Min(data.Length - info, 120000)), _ => rng.Next(data.Length) };
                int run = rng.Next(1, 9);
                for (int k = 0; k < run && at + k < data.Length; k++)
                {
                    data[at + k] = rng.Next(4) == 0 ? (byte)0xFF : (byte)rng.Next(256);
                }
            }

            if (rng.Next(20) == 0)
            {
                data = data[..rng.Next(data.Length)];
            }

            var one = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                EseSortTable table = EseSortTable.Load(data);
                for (int n = 0; n < 400; n++)
                {
                    char[] text = texts[rng.Next(texts.Count)];
                    try
                    {
                        keys++;
                        table.GetSortKey(text, SortKeyFlags.EseDefault, ids[rng.Next(ids.Length)]);
                    }
                    catch (Exception ex) when (ex is InvalidDataException or EseUnsupportedException)
                    {
                        keyRefused++;
                    }
                }
            }
            catch (InvalidDataException)
            {
                loadRefused++;
            }
            catch (Exception ex)
            {
                failures++;
                if (failures <= 10)
                {
                    Console.WriteLine($"  case {cases}: {ex.GetType().Name}: {ex.Message}");
                }
            }

            slowest = Math.Max(slowest, one.Elapsed.TotalSeconds);
        }

        Console.WriteLine($"sortkeyfuzz: {cases} damaged tables in {watch.Elapsed.TotalSeconds:F1} s, load refused {loadRefused}, keys built {keys} (refused {keyRefused}), " +
            $"failures {failures}, slowest case {slowest:F2} s");
        return failures == 0 && slowest < 10 ? 0 : 1;
    }

    /// <summary>
    /// sortkeytest &lt;SortDefault.nls&gt; &lt;oracle.jsonl&gt; [sort id]: compares the managed sort keys with the keys Windows
    /// produced for the same strings (verify\sortkey_oracle.py; first line = locale and flags).
    /// </summary>
    internal static int SortKeyTest(string tablePath, string oraclePath, Guid sortId)
    {
        EseSortTable table = EseSortTable.Load(tablePath);
        using var reader = new StreamReader(oraclePath);
        using JsonDocument header = JsonDocument.Parse(reader.ReadLine()!);
        var flags = (SortKeyFlags)header.RootElement.GetProperty("flags").GetUInt32();
        if (sortId == Guid.Empty)
        {
            sortId = new Guid(Convert.FromHexString(header.RootElement.GetProperty("customVersion").GetString()!));
        }

        long total = 0, same = 0, refused = 0, different = 0;
        var examples = new List<string>();
        var refusals = new SortedDictionary<string, long>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            using JsonDocument doc = JsonDocument.Parse(line);
            char[] text = [.. doc.RootElement.GetProperty("s").EnumerateArray().Select(e => (char)e.GetUInt16())];
            string expected = doc.RootElement.GetProperty("k").GetString()!;
            total++;
            try
            {
                string got = Convert.ToHexStringLower(table.GetSortKey(text, flags, sortId));
                if (got == expected)
                {
                    same++;
                    continue;
                }

                different++;
                if (examples.Count < 25 && (different <= 12 || different % 499 == 0))
                {
                    examples.Add($"  [{string.Join(' ', text.Select(c => ((int)c).ToString("X4", System.Globalization.CultureInfo.InvariantCulture)))}] expected {expected} got {got}");
                }
            }
            catch (InvalidDataException ex)
            {
                different++;
                if (examples.Count < 25)
                {
                    examples.Add($"  [{string.Join(' ', text.Select(c => ((int)c).ToString("X4", System.Globalization.CultureInfo.InvariantCulture)))}] expected {expected} threw {ex.Message}");
                }
            }
            catch (EseUnsupportedException ex)
            {
                refused++;
                refusals[ex.Message] = refusals.GetValueOrDefault(ex.Message) + 1;
            }
        }

        Console.WriteLine($"sortkeytest: table version 0x{table.Version:X8}, {table.SortIds.Count} sort ids, locale {header.RootElement.GetProperty("locale").GetString()}, flags 0x{(uint)flags:X}: " +
            $"sort id {sortId} ({(table.HasSortId(sortId) ? "in table" : "NOT in table")}), {total} strings, identical {same}, different {different}, refused {refused}");
        foreach (var r in refusals)
        {
            Console.WriteLine($"  refused {r.Value}: {r.Key}");
        }

        examples.ForEach(Console.WriteLine);
        return different == 0 ? 0 : 1;
    }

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

    internal static byte[] StreamBytes(Stream s)
    {
        using (s)
        {
            using var copy = new MemoryStream();
            s.CopyTo(copy);
            return copy.ToArray();
        }
    }

    /// <summary>The row's values of the key columns of <paramref name="index"/>, in segment order.</summary>
    internal static object?[] KeyValues(TableDef table, IndexDef index, Row row) =>
        [.. index.Segments.Select(s => row.Values[table.Columns.IndexOf(Column(table, s.ColumnId))])];

    /// <summary>The column of <paramref name="table"/> with this id; a key segment always names one.</summary>
    internal static ColumnDef Column(TableDef table, uint columnId) =>
        table.TryGetColumn(columnId, out ColumnDef? column) ? column : throw new EseCorruptException($"table {table.Name} has no column {columnId}");

    /// <summary>Reads every column of a row through the typed accessors and compares with the positional values.</summary>
    internal static int TypedAccess(TableDef table, Row row, object?[] reference, Action<string> bad)
    {
        int reads = 0;
        for (int i = 0; i < table.Columns.Count; i++)
        {
            string name = table.Columns[i].Name;
            if (table.GetOrdinal(name) != i)
            {
                continue; // a second column with the same name: by-name access gives the first
            }

            object? v = reference[i];
            reads++;
            bool ok = ValueEquals(Materialize(row[name]), v) && ValueEquals(Materialize(row[name.ToUpperInvariant()]), v) && row.IsNull(name) == (v is null)
                && row.GetValues(name).Count == (v is null ? 0 : v is object?[] many ? many.Length : 1);
            ok &= v switch
            {
                null => row.Get<string>(name) is null && row.GetInt64(name) is null,
                string s => row.GetString(name) == s,
                byte[] b => row.GetBytes(name)!.AsSpan().SequenceEqual(b) && StreamBytes(row.OpenStream(name)!).AsSpan().SequenceEqual(b),
                short x => row.GetInt32(name) == x && row.GetInt64(name) == x && row.Get<short>(name) == x,
                int x => row.GetInt32(name) == x && row.GetInt64(name) == x && row.Get<double>(name) == x,
                long x => row.GetInt64(name) == x,
                Guid g => row.GetGuid(name) == g,
                EseDateTime d => !d.TryGetTicks(out long ticks) || row.GetDateTime(name) == new DateTime(ticks),
                _ => true,
            };
            if (!ok)
            {
                bad($"{table.Name}.{name}: typed access differs from the positional value");
            }
        }

        return reads;
    }

    internal static bool ValueEquals(object? a, object? b) => (a, b) switch
    {
        (null, null) => true,
        (byte[] x, byte[] y) => x.AsSpan().SequenceEqual(y),
        (object?[] x, object?[] y) => x.Length == y.Length && x.Zip(y).All(p => ValueEquals(p.First, p.Second)),
        _ => Equals(a, b),
    };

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

    /// <summary>
    /// Dumps and compares every sample under <paramref name="root"/> (a directory holding expected.json and test.edb),
    /// writes the dumps, comparisons and replay counters to <paramref name="outDir"/>, and prints one table.
    /// </summary>
    internal static int Regress(Mode mode, string root, string outDir)
    {
        Directory.CreateDirectory(outDir);
        var samples = Directory.EnumerateFiles(root, "test.edb", SearchOption.AllDirectories)
            .Select(f => Path.GetDirectoryName(f)!)
            .Where(d => File.Exists(Path.Combine(d, "expected.json")) || File.Exists(Path.Combine(d, "regress.json")))
            .OrderBy(d => Path.GetRelativePath(root, d), StringComparer.Ordinal)
            .ToList();

        var original = Console.Out;
        Console.WriteLine($"regress mode {mode}: {samples.Count} samples under {root}");
        Console.WriteLine($"{"sample",-30} {"state",-15} {"values",7} {"mismatch",8} {"applied",8} {"skipped",8} {"undone",7} {"unimpl",7} {"pages",6} result");
        int failing = 0;
        long totalMismatch = 0;
        foreach (var dir in samples)
        {
            string name = Path.GetRelativePath(root, dir).Replace('\\', '_').Replace('/', '_');
            string json = Path.Combine(outDir, name + ".json");
            string cmpPath = Path.Combine(outDir, name + ".compare.txt");
            var cmpText = new StringWriter();
            var side = RegressSidecar.Load(Path.Combine(dir, "regress.json"));
            string expectedPath = Path.Combine(dir, "expected.json");
            DumpResult dr;
            int cmpRc = -1;
            long compared = -1, mismatch = -1;
            string extra = "";
            try
            {
                Console.SetOut(TextWriter.Null);
                dr = DumpCore(Path.Combine(dir, "test.edb"), json, mode, verbose: false, side.ToOptions());
                if (dr.Rc == 0 && File.Exists(expectedPath) && side.ExpectError is null)
                {
                    Console.SetOut(cmpText);
                    cmpRc = Compare(json, expectedPath);
                }

                if (side.DefaultMustFail is not null)
                {
                    var d2 = DumpCore(Path.Combine(dir, "test.edb"), json + ".default.json", mode, verbose: false, null);
                    if (d2.Rc == 0 || d2.ErrorType != side.DefaultMustFail)
                    {
                        extra = $"default options did not fail with {side.DefaultMustFail} (rc {d2.Rc} {d2.ErrorType})";
                    }
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                dr = new DumpResult(1, "error", null, $"{ex.GetType().Name}: {ex.Message}", ErrorType: ex.GetType().Name);
            }
            finally
            {
                Console.SetOut(original);
            }

            File.WriteAllText(cmpPath, cmpText.ToString());
            var m = System.Text.RegularExpressions.Regex.Match(cmpText.ToString(), @"TOTAL values\+schema compared (\d+), mismatches (\d+)");
            if (m.Success)
            {
                compared = long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                mismatch = long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                totalMismatch += mismatch;
            }

            var rs = dr.Stats;
            long applied = rs is null ? 0 : rs.Applied.Values.Sum();
            long skipped = rs is null ? 0 : rs.SkippedDbtime.Values.Sum();
            long undone = rs is null ? 0 : rs.Undone.Values.Sum();
            long unimpl = rs is null ? 0 : rs.Unimplemented.Values.Sum();
            long pages = rs is null ? 0 : rs.PagesChanged;
            string result;
            if (side.ExpectError is not null)
            {
                result = dr.Rc != 0 && dr.ErrorType == side.ExpectError
                    ? "OK (refused: " + dr.ErrorType + ")"
                    : $"ERROR expected {side.ExpectError}, got rc {dr.Rc} {dr.ErrorType}";
            }
            else if (dr.Rc != 0)
            {
                result = "ERROR " + dr.Error;
            }
            else if (mismatch < 0)
            {
                result = "ERROR no compare total";
            }
            else
            {
                result = mismatch == 0 && cmpRc == 0 ? "OK" : "MISMATCH";
            }

            if (result.StartsWith("OK", StringComparison.Ordinal) && side.ExpectCorrections is int ec && dr.Corrections != ec)
            {
                result = $"ERROR expected {ec} corrections, got {dr.Corrections}";
            }

            string recDir = dir + "_recovered";
            if (result == "OK" && mode == Mode.Auto && File.Exists(Path.Combine(recDir, "test.edb")))
            {
                // Strict page-level comparison against the engine-recovered copy (ReplayStrict.cs); fails on any non-benign difference.
                var sr = ReplayStrict.Compare(Path.Combine(dir, "test.edb"), Path.Combine(recDir, "test.edb"));
                using (var sw = new StreamWriter(Path.Combine(outDir, name + ".strict.txt")))
                {
                    ReplayStrict.Write(sw, sr);
                }

                result = sr.NonBenign == 0 ? $"OK (strict: {sr.BenignCount} benign)" : $"STRICT {sr.NonBenign} non-benign differences (see {name}.strict.txt)";
            }

            if (result.StartsWith("OK", StringComparison.Ordinal) && side.ExpectShadow is bool es && dr.CatalogFromShadow != es)
            {
                result = $"ERROR expected CatalogFromShadow={es}, got {dr.CatalogFromShadow}";
            }

            if (result.StartsWith("OK", StringComparison.Ordinal) && dr.Backstops != 0)
            {
                result = $"ERROR {dr.Backstops} backstop conversions";
            }

            if (result.StartsWith("OK", StringComparison.Ordinal) && extra.Length > 0)
            {
                result = "ERROR " + extra;
            }
            else if (result.StartsWith("OK", StringComparison.Ordinal) && dr.Corrections > 0)
            {
                result += $" ({dr.Corrections} corrected)";
            }

            if (!result.StartsWith("OK", StringComparison.Ordinal))
            {
                failing++;
            }

            string Cell(long v) => v < 0 ? "-" : v.ToString(CultureInfo.InvariantCulture);
            Console.WriteLine($"{name,-30} {dr.State,-15} {Cell(compared),7} {Cell(mismatch),8} {applied,8} {skipped,8} {undone,7} {unimpl,7} {pages,6} {result}");
        }

        Console.WriteLine($"regress: {samples.Count - failing} of {samples.Count} OK, {failing} not OK, total mismatches {totalMismatch}");
        return failing == 0 ? 0 : 1;
    }
}