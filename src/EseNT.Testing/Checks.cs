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
using EseNT.Core.Values;
using static EseNT.Cli.Program;

namespace EseNT.Testing;

/// <summary>
/// The whole-database checks: each reads one database (or one corpus) every way the library offers and counts what does
/// not agree. They print a summary line with counts only (never cell contents) and return 0 when nothing differs.
/// </summary>
internal static partial class Checks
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
}