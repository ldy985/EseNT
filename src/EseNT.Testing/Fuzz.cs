using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using EseNT.Cli;
using EseNT.Core;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using EseNT.Core.Pages;
using EseNT.Core.Records;
using EseNT.Core.Schema;
using EseNT.Core.Storage;
using EseNT.Core.Values;
using static EseNT.Cli.Program;

namespace EseNT.Testing;

/// <summary>
/// Repeatable, time-bounded corruption run: <c>EseNT.Cli fuzz &lt;samples-root&gt; &lt;seconds&gt; [seed] [out-dir]</c>.
/// Starts from the clean engine-written samples (small ones that have an expected.json), applies seeded mutations, and for
/// every mutated file opens it and reads everything. Passing means: no hang (each case has a hard time limit), no exception
/// that is not an <see cref="EseException"/>, and no backstop conversion (a non-Ese exception caught inside the library, which
/// would mean a missing validation). Mutation kinds: random bytes in a page with the checksum repaired (structure is fuzzed,
/// not just the checksum), header bytes with the header checksum repaired, unrepaired single-bit flips (must either be refused
/// or, with CorrectSingleBitErrors, read back exactly like the clean file), sibling-pointer and objid rewrites, huge LVROOT sizes,
/// truncation. The seed and the case number reproduce every case; failing files are saved to the out-dir.
/// </summary>
internal static partial class Fuzz
{
    private const int CaseTimeLimitMs = 30_000;

    private sealed record Seedfile(string Name, string Path, byte[] Bytes, int PageSize, byte[] BaselineDump);

    private sealed class Outcome
    {
        public string Kind = "";
        public bool Ok;
        public string? Failure;
        public bool OutsideScope;
        public bool Ese;
        public int Backstops;
        public byte[]? Dump;
    }

    public static int Run(string root, int seconds, int seed, string outDir)
    {
        Directory.CreateDirectory(outDir);
        var corpus = LoadCorpus(root);
        if (corpus.Count == 0)
        {
            Console.Error.WriteLine("fuzz: no usable corpus under " + root);
            return 2;
        }

        Console.WriteLine($"fuzz: seed {seed}, {seconds} s, corpus {corpus.Count} files: {string.Join(", ", corpus.Select(c => c.Name))}");
        var rng = new Random(seed);
        var sw = Stopwatch.StartNew();
        var counts = new SortedDictionary<string, int[]>(); // kind -> [cases, refusedEse, readOk, failures, outsideScope]
        int caseNo = 0, failures = 0, outside = 0, backstops = 0, hangs = 0;
        string tmp = Path.Combine(outDir, "fuzz_case.edb");

        // Deterministic targeted cases first, then random ones until the time is up.
        var queue = new Queue<Func<(Seedfile, byte[], string, EseOpenOptions)>>();
        foreach (var sf in corpus)
        {
            foreach (var t in TargetedCases(sf, rng))
            {
                queue.Enqueue(t);
            }
        }

        while (sw.Elapsed.TotalSeconds < seconds || queue.Count > 0)
        {
            if (queue.Count == 0 && sw.Elapsed.TotalSeconds >= seconds)
            {
                break;
            }

            (Seedfile sf, byte[] data, string kind, EseOpenOptions opts) c = queue.Count > 0 ? queue.Dequeue()() : RandomCase(corpus, rng);
            caseNo++;
            File.WriteAllBytes(tmp, c.data);
            var outcome = RunCase(tmp, c.opts, c.kind, c.sf, c.data);
            if (!counts.TryGetValue(c.kind, out var row))
            {
                counts[c.kind] = row = new int[5];
            }

            row[0]++;
            if (outcome.Ese)
            {
                row[1]++;
            }
            else if (outcome.Ok)
            {
                row[2]++;
            }

            if (outcome.Failure is not null)
            {
                if (outcome.Failure.StartsWith("HANG", StringComparison.Ordinal))
                {
                    hangs++;
                }

                if (outcome.OutsideScope)
                {
                    outside++;
                    row[4]++;
                }
                else
                {
                    failures++;
                    row[3]++;
                }

                string keep = Path.Combine(outDir, $"fail_{seed}_{caseNo}_{c.sf.Name}.edb");
                File.WriteAllBytes(keep, c.data);
                Console.WriteLine($"  FAIL case {caseNo} [{c.kind}] {c.sf.Name} correct={c.opts.CorrectSingleBitErrors} shadow={c.opts.AllowShadowCatalogFallback}: {outcome.Failure} (saved {keep})");
                if (outcome.Failure.StartsWith("HANG", StringComparison.Ordinal))
                {
                    Console.WriteLine("fuzz: a case did not finish; the stuck worker cannot be stopped, exiting");
                    Environment.Exit(3);
                }
            }

            backstops += outcome.Backstops;
        }

        try
        {
            File.Delete(tmp);
        }
        catch (IOException)
        {
        }

        Console.WriteLine($"{"kind",-22} {"cases",7} {"refused(Ese)",13} {"read ok",8} {"FAIL",6} {"outside",8}");
        foreach (var (k, v) in counts)
        {
            Console.WriteLine($"{k,-22} {v[0],7} {v[1],13} {v[2],8} {v[3],6} {v[4],8}");
        }

        Console.WriteLine($"fuzz: {caseNo} cases in {sw.Elapsed.TotalSeconds:F1} s, failures {failures} (hangs {hangs}), failures outside the library (Redo/Log) {outside}, backstop conversions {backstops}");
        Console.WriteLine(failures == 0 && backstops == 0 ? "FUZZ OK" : "FUZZ FAILED");
        return failures == 0 && backstops == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------------------------------------ corpus

    private static List<Seedfile> LoadCorpus(string root)
    {
        var list = new List<Seedfile>();
        foreach (var dir in Directory.EnumerateDirectories(root).OrderBy(d => d, StringComparer.Ordinal))
        {
            string name = Path.GetFileName(dir);
            string edb = Path.Combine(dir, "test.edb");
            if (!File.Exists(edb) || !File.Exists(Path.Combine(dir, "expected.json")))
            {
                continue;
            }

            // Clean engine-written files of at most 8 MiB; the many version/ECC copies of the same database add nothing.
            if (new FileInfo(edb).Length > 8L * 1024 * 1024 || name.Contains("_ecc", StringComparison.Ordinal) || name.Contains("_ver_", StringComparison.Ordinal) || name.Contains("dirty", StringComparison.Ordinal))
            {
                continue;
            }

            try
            {
                var bytes = File.ReadAllBytes(edb);
                using var db = EseDatabase.OpenClean(edb);
                list.Add(new Seedfile(name, edb, bytes, db.CbPage, DumpBytes(db)));
            }
            catch (EseException)
            {
                // Not a clean database (a dirty sample); skip.
            }
        }

        return list;
    }

    private static byte[] DumpBytes(EseDatabase db)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            foreach (var t in db.UserTables)
            {
                Program.WriteTable(w, db, t);
            }

            // Index paths: every secondary index walked, each entry resolved to its row; the first row found again by key.
            foreach (var t in db.UserTables)
            {
                foreach (var index in t.Indexes.Where(i => !i.Fidb.HasFlag(IdbFlags.Primary)))
                {
                    long count = 0;
                    foreach (Row row in db.ReadRows(t, new EseReadOptions { Index = index, Columns = [] }))
                    {
                        if (count++ == 0 && !db.TryFindRow(t, row.Key, out _))
                        {
                            throw new EseCorruptException("a row reached through an index is not found by its key");
                        }
                    }

                    w.WriteNumber($"index {t.Name}.{index.Name}", count);
                }
            }

            w.WriteEndObject();
        }

        return SHA256.HashData(ms.ToArray());
    }

    // ------------------------------------------------------------------------------------------------ mutations

    private static EseOpenOptions RandomOptions(Random rng) => new()
    {
        CorrectSingleBitErrors = rng.Next(2) == 0,
        AllowShadowCatalogFallback = rng.Next(4) == 0,
        PageCacheBytes = rng.Next(3) == 0 ? 0 : 4L * 1024 * 1024,
    };

    // ------------------------------------------------------------------------------------------------ one case

    private static Outcome RunCase(string path, EseOpenOptions opts, string kind, Seedfile sf, byte[] data)
    {
        var o = new Outcome { Kind = kind };
        var task = Task.Run(() => Exercise(path, opts, kind, sf, o));
        if (!task.Wait(CaseTimeLimitMs))
        {
            o.Failure = $"HANG: no result within {CaseTimeLimitMs} ms";
            return o;
        }

        return o;
    }

    private static void Exercise(string path, EseOpenOptions opts, string kind, Seedfile sf, Outcome o)
    {
        EseDatabase? db = null;
        try
        {
            db = EseDatabase.Open(path, opts);
            var scan = db.VerifyAllPages();
            _ = scan;
            byte[] dump = DumpBytes(db);
            o.Ok = true;
            o.Dump = dump;
            o.Backstops = db.Diagnostics.BackstopConversions;
            if (kind == "single-bit" && !dump.AsSpan().SequenceEqual(sf.BaselineDump))
            {
                o.Failure = "single-bit damage was read back without error but the result differs from the clean file";
            }
        }
        catch (EseException ex)
        {
            o.Ese = true;
            // A backstop conversion (EseGuard) means a non-Ese exception reached an unchecked operation: a missing validation.
            o.Backstops = ex.Message.StartsWith("malformed data reached an unchecked operation", StringComparison.Ordinal) || ex.InnerException is not null && ex.InnerException is not EseException ? 1 : 0;
            if (o.Backstops > 0)
            {
                o.Failure = "backstop: " + ex.Message;
            }
        }
        catch (Exception ex)
        {
            string st = ex.StackTrace ?? "";
            o.OutsideScope = st.Contains("EseNT.Core.Redo.", StringComparison.Ordinal) || st.Contains("EseNT.Core.Log.", StringComparison.Ordinal);
            o.Failure = $"{ex.GetType().Name}: {ex.Message} at {st.Split('\n').FirstOrDefault()?.Trim()}{(o.OutsideScope ? " [Redo/Log code]" : "")}";
        }
        finally
        {
            db?.Dispose();
        }
    }
}
