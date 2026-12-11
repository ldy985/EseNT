using EseNT.Core;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using EseNT.Core.Pages;
using EseNT.Core.Redo;
using EseNT.Core.Redo.Internal;

namespace EseNT.Cli;

/// <summary>
/// Strict page-level comparison of a replayed dirty database against the copy recovered by the real engine (the sample's
/// *_recovered directory). Every page of every tree is compared: primary trees, secondary indexes, long values, the
/// catalog, and the space trees that the replay reproduces (pages the replay keeps opaque are counted, not compared).
/// Compared per page: dbtime, flags, objid, links, external header, node count, and per node the key, data and the
/// deleted and version bits. A difference is reported as benign only when it has been proven harmless
/// (REVIEW_replay.md finding 12); anything else is a failure.
/// </summary>
internal static class ReplayStrict
{
    /// <summary>Result of one strict comparison.</summary>
    internal sealed class Result
    {
        public int PagesCompared { get; set; }
        public int PagesOpaque { get; set; }
        public SortedDictionary<string, List<int>> Benign { get; } = new();
        public SortedDictionary<string, List<int>> Failures { get; } = new();
        public string? ReplayError { get; set; }
        public int NonBenign => Failures.Values.Sum(v => v.Count) + (ReplayError is null ? 0 : 1);
        public int BenignCount => Benign.Values.Sum(v => v.Count);
    }

    /// <summary>
    /// Compares the replayed <paramref name="dirtyEdb"/> (logs in its directory) with the recovered copy.
    /// Benign categories: (1) page flag 0x2000 (NewChecksumFormat, set when the engine flushes a page);
    /// (2) node version bit 0x1 (state of the engine's version store at recovery end, not logical content);
    /// (3) engine dbtime ahead of the replay's (the engine's recovery end touches pages the logical replay does not);
    /// (4) tag 0 prefix of a non-root page (the engine's choice of key-prefix compression; the keys are identical).
    /// </summary>
    public static Result Compare(string dirtyEdb, string recoveredEdb, bool includeSpace = true)
    {
        var res = new Result();
        EseDatabase dirty;
        try
        {
            dirty = EseDatabase.OpenWithReplay(dirtyEdb).Db;
        }
        catch (Exception ex) when (ex is EseException)
        {
            res.ReplayError = $"{ex.GetType().Name}: {ex.Message}";
            return res;
        }

        using (dirty)
        using (var rec = EseDatabase.Open(recoveredEdb))
        {
            int pages = (int)(new FileInfo(recoveredEdb).Length / dirty.CbPage) - 1;
            for (int pg = 1; pg < pages; pg++)
            {
                PageImage x, y;
                bool inOv = dirty.Overlay!.TryGet((uint)pg, out var o);
                try
                {
                    x = inOv ? o! : dirty.LoadPageForReplay((uint)pg);
                    y = rec.LoadPageForReplay((uint)pg);
                }
                catch (EseCorruptException e)
                {
                    Add(res.Failures, "page unreadable on one side: " + e.Message.Split(':')[^1].Trim(), pg);
                    continue;
                }

                bool ex = x.Nodes.Count == 0 && x.Dbtime == 0 && x.Flags == 0;
                bool ey = y.Nodes.Count == 0 && y.Dbtime == 0 && y.Flags == 0;
                if (ex && ey)
                {
                    continue;
                }

                if (x.Opaque)
                {
                    res.PagesOpaque++;
                    if (!includeSpace)
                    {
                        continue;
                    }

                    // An opaque page is a space-tree page whose content the replay does not reproduce: only identity is checked.
                    if (x.ObjidFdp != y.ObjidFdp)
                    {
                        Add(res.Failures, $"opaque page objid {x.ObjidFdp} vs {y.ObjidFdp}", pg);
                    }

                    continue;
                }

                res.PagesCompared++;
                ComparePage(res, pg, x, y);
            }

            foreach (var (pgn, img) in dirty.Overlay!.Entries)
            {
                if (img.Opaque)
                {
                    continue;
                }

                try
                {
                    var back = PageImage.FromBytes((uint)pgn, dirty.CbPage, img.ToBytes());
                    string? bad = null;
                    if (back.Nodes.Count != img.Nodes.Count)
                    {
                        bad = $"count {img.Nodes.Count} -> {back.Nodes.Count}";
                    }
                    else if (back.Flags != img.Flags)
                    {
                        bad = "flags";
                    }
                    else
                    {
                        for (int i = 0; i < img.Nodes.Count && bad is null; i++)
                        {
                            if (!back.Nodes[i].Key.AsSpan().SequenceEqual(img.Nodes[i].Key)
                                || !back.Nodes[i].Data.AsSpan().SequenceEqual(img.Nodes[i].Data)
                                || ((byte)back.Nodes[i].Flags & 3) != ((byte)img.Nodes[i].Flags & 3))
                            {
                                bad = $"node {i}";
                            }
                        }
                    }

                    if (bad is not null)
                    {
                        Add(res.Failures, "overlay page changes when serialized and read back (" + bad + ")", unchecked((int)pgn));
                    }
                }
                catch (Exception e) when (e is EseException)
                {
                    Add(res.Failures, "overlay page cannot be serialized: " + e.Message.Split(':')[^1].Trim(), unchecked((int)pgn));
                }
            }
        }

        return res;
    }

    private static void ComparePage(Result res, int pg, PageImage x, PageImage y)
    {
        if (x.Dbtime > y.Dbtime)
        {
            Add(res.Failures, "reader dbtime ahead of the engine's", pg);
        }
        else if (x.Dbtime < y.Dbtime)
        {
            Add(res.Benign, "engine dbtime ahead (recovery-end work)", pg);
        }

        uint fx = (uint)x.Flags & ~0x18000u, fy = (uint)y.Flags & ~0x18000u;
        if (fx != fy)
        {
            if ((fx & ~0x2000u) == (fy & ~0x2000u))
            {
                Add(res.Benign, "page flag 0x2000 (NewChecksumFormat) set at flush", pg);
            }
            else
            {
                Add(res.Failures, $"page flags 0x{fx:X} vs engine 0x{fy:X}", pg);
            }
        }

        if (x.ObjidFdp != y.ObjidFdp)
        {
            Add(res.Failures, $"objid {x.ObjidFdp} vs engine {y.ObjidFdp}", pg);
        }

        if (x.PgnoPrev != y.PgnoPrev || x.PgnoNext != y.PgnoNext)
        {
            Add(res.Failures, "sibling links differ", pg);
        }

        bool isRoot = y.Flags.HasFlag(PageFlags.Root);
        if (!x.ExternalHeader.AsSpan().SequenceEqual(y.ExternalHeader))
        {
            // Tag 0 of a non-root page is the key prefix the engine chose; the replay recomputes it. Keys are compared below.
            Add(isRoot ? res.Failures : res.Benign, isRoot ? "root page external header differs" : "non-root tag 0 prefix choice", pg);
        }

        if (x.Nodes.Count != y.Nodes.Count)
        {
            Add(res.Failures, $"node count {x.Nodes.Count} vs engine {y.Nodes.Count}", pg);
            return;
        }

        for (int i = 0; i < x.Nodes.Count; i++)
        {
            if (!x.Nodes[i].Key.AsSpan().SequenceEqual(y.Nodes[i].Key))
            {
                Add(res.Failures, "node key differs", pg);
                return;
            }

            if (!x.Nodes[i].Data.AsSpan().SequenceEqual(y.Nodes[i].Data))
            {
                Add(res.Failures, "node data differs", pg);
                return;
            }

            if (((byte)x.Nodes[i].Flags & 2) != ((byte)y.Nodes[i].Flags & 2))
            {
                Add(res.Failures, "node deleted bit differs", pg);
                return;
            }

            if (((byte)x.Nodes[i].Flags & 1) != ((byte)y.Nodes[i].Flags & 1))
            {
                Add(res.Benign, "node version bit (version store state)", pg);
            }
        }
    }

    private static void Add(SortedDictionary<string, List<int>> d, string k, int pg)
    {
        if (!d.TryGetValue(k, out var l))
        {
            d[k] = l = new List<int>();
        }

        l.Add(pg);
    }

    /// <summary>Writes the categories with counts and sample pages.</summary>
    public static void Write(TextWriter w, Result r)
    {
        w.WriteLine($"pages compared {r.PagesCompared}, opaque (identity only) {r.PagesOpaque}");
        if (r.ReplayError is not null)
        {
            w.WriteLine("REPLAY FAILED: " + r.ReplayError);
        }

        foreach (var (k, v) in r.Failures)
        {
            w.WriteLine($"FAIL   {v.Count,6}  {k}   e.g. pages {string.Join(",", v.Take(8))}");
        }

        foreach (var (k, v) in r.Benign)
        {
            w.WriteLine($"benign {v.Count,6}  {k}   e.g. pages {string.Join(",", v.Take(8))}");
        }

        w.WriteLine($"strict: {r.NonBenign} non-benign, {r.BenignCount} benign");
    }
}