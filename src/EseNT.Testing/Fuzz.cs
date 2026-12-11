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
internal static class Fuzz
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

    private static (Seedfile, byte[], string, EseOpenOptions) RandomCase(List<Seedfile> corpus, Random rng)
    {
        var sf = corpus[rng.Next(corpus.Count)];
        byte[] data = (byte[])sf.Bytes.Clone();
        int pages = data.Length / sf.PageSize - 2;
        var opts = RandomOptions(rng);
        switch (rng.Next(9))
        {
            case 0:
            case 1:
            {
                int n = 1 + rng.Next(3);
                for (int k = 0; k < n; k++)
                {
                    int pgno = PickDataPage(data, sf.PageSize, pages, rng);
                    int flips = 1 + rng.Next(6);
                    for (int f = 0; f < flips; f++)
                    {
                        MutateByte(data, sf.PageSize, pgno, rng);
                    }

                    RepairPage(data, sf.PageSize, pgno);
                }

                return (sf, data, "page-bytes-repaired", opts);
            }
            case 2:
            {
                // Header region of a page (first 0x28 bytes after the checksum, or the tag array at the end).
                int pgno = PickDataPage(data, sf.PageSize, pages, rng);
                long baseOff = (pgno + 1L) * sf.PageSize;
                int off = rng.Next(2) == 0 ? 8 + rng.Next(0x30) : sf.PageSize - 1 - rng.Next(Math.Min(96, sf.PageSize));
                data[baseOff + off] = (byte)rng.Next(256);
                RepairPage(data, sf.PageSize, pgno);
                return (sf, data, "page-hdr-tags-repaired", opts);
            }
            case 3:
            {
                int pgno = PickDataPage(data, sf.PageSize, pages, rng);
                long baseOff = (pgno + 1L) * sf.PageSize;
                int bit = rng.Next(sf.PageSize * 8);
                data[baseOff + (bit / 8)] ^= (byte)(1 << (bit % 8));
                opts = new EseOpenOptions { CorrectSingleBitErrors = true, PageCacheBytes = opts.PageCacheBytes };
                return (sf, data, "single-bit", opts);
            }
            case 4:
            {
                // Header page bytes; the header checksum is repaired so the damage reaches the field validation.
                int copy = rng.Next(3) == 0 ? 1 : 0;
                int off = rng.Next(2) == 0 ? rng.Next(0x300) : rng.Next(sf.PageSize);
                data[(copy * sf.PageSize) + Math.Max(off, 4)] = (byte)rng.Next(256);
                RepairHeader(data, sf.PageSize, copy);
                if (rng.Next(2) == 0)
                {
                    RepairHeader(data, sf.PageSize, 1 - copy);
                }

                return (sf, data, "header-repaired", opts);
            }
            case 5:
            {
                int pgno = PickDataPage(data, sf.PageSize, pages, rng);
                long baseOff = (pgno + 1L) * sf.PageSize;
                uint[] vals = { 0, 1, (uint)pgno, (uint)(pgno > 1 ? pgno - 1 : 2), (uint)rng.Next(pages + 4), 0xFFFFFFFF, (uint)pages + 100 };
                int field = new[] { 0x10, 0x14, 0x18 }[rng.Next(3)];
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan((int)(baseOff + field)), vals[rng.Next(vals.Length)]);
                RepairPage(data, sf.PageSize, pgno);
                return (sf, data, "sibling-objid-rewrite", opts);
            }
            case 6:
            {
                int len = rng.Next(2) == 0 ? rng.Next(data.Length) : (rng.Next(pages + 2) * sf.PageSize) + rng.Next(3);
                Array.Resize(ref data, Math.Max(len, 0));
                return (sf, data, "truncate", opts);
            }
            case 7:
            {
                // Zero a page or fill it with a pattern (checksum repaired for the pattern).
                int pgno = PickDataPage(data, sf.PageSize, pages, rng);
                long baseOff = (pgno + 1L) * sf.PageSize;
                if (rng.Next(2) == 0)
                {
                    data.AsSpan((int)baseOff, sf.PageSize).Clear();
                }
                else
                {
                    rng.NextBytes(data.AsSpan((int)baseOff + 8, sf.PageSize - 8));
                    RepairPage(data, sf.PageSize, pgno);
                }

                return (sf, data, "page-garbage", opts);
            }
            default:
            {
                // Catalog pages (pgno 4 and 24, the shadow) are the entry point: aim at them.
                int pgno = rng.Next(2) == 0 ? 4 : 24;
                if (pgno > pages)
                {
                    pgno = 4;
                }

                int n = 1 + rng.Next(4);
                for (int f = 0; f < n; f++)
                {
                    MutateByte(data, sf.PageSize, pgno, rng);
                }

                RepairPage(data, sf.PageSize, pgno);
                return (sf, data, "catalog-page", opts);
            }
        }
    }

    private static IEnumerable<Func<(Seedfile, byte[], string, EseOpenOptions)>> TargetedCases(Seedfile sf, Random rng)
    {
        int pages = sf.Bytes.Length / sf.PageSize - 2;
        // Leaf pages with a successor: next := self, next := previous page, prev := next; LVROOT sizes set huge.
        var leafPages = new List<int>();
        var lvRoots = new List<(int Pgno, int Off)>();
        for (int pgno = 1; pgno <= pages; pgno++)
        {
            var buf = sf.Bytes.AsSpan((pgno + 1) * sf.PageSize, sf.PageSize).ToArray();
            if (buf.AsSpan().IndexOfAnyExcept((byte)0) < 0 || !EseChecksum.VerifyPage(buf, (uint)pgno, sf.PageSize, out _))
            {
                continue;
            }

            Page page;
            try
            {
                page = new Page((uint)pgno, sf.PageSize, buf);
                if (page.Header.Flags.HasFlag(PageFlags.Leaf) && page.Header.PgnoNext != 0)
                {
                    leafPages.Add(pgno);
                }

                if (page.Header.Flags.HasFlag(PageFlags.Leaf | PageFlags.LongValue))
                {
                    page.ValidateLayout();
                    var prefix = page.CommonPrefix();
                    for (int itag = page.Header.CtagReserved; itag < page.Header.ItagMicFree && lvRoots.Count < 12; itag++)
                    {
                        var n = page.ReadNode(itag, prefix);
                        if (!n.Flags.HasFlag(NodeFlags.Deleted) && n.Data.Length is 8 or 9 && n.KeyLength is 4 or 8)
                        {
                            int idx = buf.AsSpan().IndexOf(n.Data);
                            if (idx >= 0)
                            {
                                lvRoots.Add((pgno, idx + 4));
                            }
                        }
                    }
                }
            }
            catch (EseException)
            {
            }
        }

        foreach (int pgno in leafPages.OrderBy(_ => rng.Next()).Take(6))
        {
            foreach (var (label, field, value) in new (string, int, uint)[]
                     {
                         ("next=self", 0x14, (uint)pgno), ("next=prev-of-prev", 0x14, (uint)Math.Max(1, pgno - 2)), ("prev=self", 0x10, (uint)pgno), ("next=huge", 0x14, 0x7FFFFFFF),
                     })
            {
                int p = pgno;
                string lab = label;
                int fl = field;
                uint v = value;
                yield return () =>
                {
                    byte[] d = (byte[])sf.Bytes.Clone();
                    BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan((p + 1) * sf.PageSize + fl), v);
                    RepairPage(d, sf.PageSize, p);
                    return (sf, d, "targeted:" + lab, new EseOpenOptions { PageCacheBytes = 0 });
                };
            }
        }

        foreach (var (pgno, off) in lvRoots.OrderBy(_ => rng.Next()).Take(8))
        {
            foreach (uint size in new uint[] { 0xFFFFFFF0, 0x7FFFFFC7, 0x40000000, 0x01000000, 0 })
            {
                int p = pgno, o = off;
                uint s = size;
                yield return () =>
                {
                    byte[] d = (byte[])sf.Bytes.Clone();
                    BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan((p + 1) * sf.PageSize + o), s);
                    RepairPage(d, sf.PageSize, p);
                    return (sf, d, "targeted:lvroot-size", EseOpenOptions.Default);
                };
            }
        }
    }

    private static int PickDataPage(byte[] data, int pageSize, int pages, Random rng)
    {
        for (int i = 0; i < 50; i++)
        {
            int pgno = 1 + rng.Next(Math.Max(1, pages));
            if (data.AsSpan((pgno + 1) * pageSize, pageSize).IndexOfAnyExcept((byte)0) >= 0)
            {
                return pgno;
            }
        }

        return 1;
    }

    private static void MutateByte(byte[] data, int pageSize, int pgno, Random rng)
    {
        long baseOff = (pgno + 1L) * pageSize;
        int off = rng.Next(4) switch
        {
            0 => 8 + rng.Next(0x30),
            1 => pageSize - 1 - rng.Next(Math.Min(128, pageSize)),
            _ => 8 + rng.Next(pageSize - 8),
        };
        switch (rng.Next(3))
        {
            case 0: data[baseOff + off] = (byte)rng.Next(256); break;
            case 1: data[baseOff + off] ^= (byte)(1 << rng.Next(8)); break;
            default: data[baseOff + off] = rng.Next(2) == 0 ? (byte)0 : (byte)0xFF; break;
        }
    }

    /// <summary>Recomputes the stored checksum of page <paramref name="pgno"/> (old XOR32 or the new ECC format, including large pages).</summary>
    internal static void RepairPage(byte[] data, int pageSize, int pgno)
    {
        var page = data.AsSpan((pgno + 1) * pageSize, pageSize);
        bool newFormat = ((PageFlags)BinaryPrimitives.ReadUInt32LittleEndian(page[0x24..])).HasFlag(PageFlags.NewChecksumFormat);
        if (!newFormat)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(page, ((ulong)(uint)pgno << 32) | EseChecksum.OldXor(page));
            return;
        }

        if (pageSize <= 0x2000)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(page, EseChecksum.NewBlock(page, (uint)pgno, true));
            return;
        }

        int blk = pageSize <= 0x4000 ? 0x1000 : 0x2000;
        for (int k = 1; k <= 3 && (k + 1) * blk <= pageSize; k++)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(page[(40 + (8 * (k - 1)))..], EseChecksum.NewBlock(page.Slice(k * blk, blk), (uint)pgno, false));
        }

        BinaryPrimitives.WriteUInt64LittleEndian(page, EseChecksum.NewBlock(page[..blk], (uint)pgno, true));
    }

    private static void RepairHeader(byte[] data, int pageSize, int copy)
    {
        var h = data.AsSpan(copy * pageSize, pageSize);
        BinaryPrimitives.WriteUInt32LittleEndian(h, EseChecksum.OldXor(h));
    }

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