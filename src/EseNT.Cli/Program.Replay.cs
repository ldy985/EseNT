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
using EseNT.Core.Redo.Internal;
using EseNT.Core.Schema;
using EseNT.Core.Storage;
using Microsoft.Extensions.Logging;

namespace EseNT.Cli;

internal static partial class Program
{
    /// <summary>Lists visible (not fNDDeleted) nodes with at least minData data bytes on every replayed page.</summary>
    internal static int ReplayScan(string edbPath, int minData)
    {
        var (db, _) = EseDatabase.OpenWithReplay(edbPath);
        foreach (var (pgno, pg) in db.Overlay!.Entries.OrderBy(kv => kv.Key).Select(kv => (kv.Key, kv.Value)))
        {
            for (int i = 0; i < pg.Nodes.Count; i++)
            {
                var n = pg.Nodes[i];
                if (!n.Flags.HasFlag(NodeFlags.Deleted) && n.Data.Length >= minData)
                {
                    Console.WriteLine($"page {pgno} objid {pg.ObjidFdp} leaf {pg.Flags.HasFlag(PageFlags.Leaf)} iline {i} flags 0x{(byte)n.Flags:X} key {Convert.ToHexString(n.Key)} data {n.Data.Length} head {Convert.ToHexString(n.Data.AsSpan(0, Math.Min(8, n.Data.Length)))} last {pg.LastTouch}");
                }
            }
        }

        return 0;
    }

    /// <summary>Prints one replayed page: header, tag 0 prefix and every node key and data (hex).</summary>
    internal static int ReplayPage(string edbPath, int pgno)
    {
        var (db, _) = EseDatabase.OpenWithReplay(edbPath);
        var pg = db.Overlay!.Get(db, (uint)pgno);
        Console.WriteLine($"page {pgno} dbtime {pg.Dbtime} flags 0x{(uint)pg.Flags:X} objid {pg.ObjidFdp} extHdr {Convert.ToHexString(pg.ExternalHeader)} nodes {pg.Nodes.Count} opaque {pg.Opaque} last {pg.LastTouch}");
        for (int i = 0; i < pg.Nodes.Count; i++)
        {
            var n = pg.Nodes[i];
            Console.WriteLine($"  [{i,3}] flags 0x{(byte)n.Flags:X} key {Convert.ToHexString(n.Key)} data {Convert.ToHexString(n.Data)}");
        }

        return 0;
    }

    /// <summary>
    /// Compares every page of the replay result (overlay over the dirty file) with a recovered file, by logical content:
    /// flags, objidFDP, prev/next, nodes (key, data, node flags 0x1/0x2). Checksum, dbtime, free space and tag 0 are ignored.
    /// Reports the number of differing pages and the first differences with the record that last touched the page.
    /// </summary>
    internal static int PageDiff(string dirtyPath, string recoveredPath)
    {
        var (dirty, stats) = EseDatabase.OpenWithReplay(dirtyPath, options: new EseOpenOptions { ReplayStopOnError = true });
        Console.WriteLine(stats.Error is null ? "replay: complete" : $"replay stopped: {stats.Error}");
        using var recovered = EseDatabase.Open(recoveredPath);
        using (dirty)
        {
            int pageSize = dirty.CbPage;
            long pages = new FileInfo(recoveredPath).Length / pageSize - 1;
            int compared = 0, differ = 0, shown = 0, unreadable = 0, opaque = 0;
            var categories = new Dictionary<string, int>(StringComparer.Ordinal);
            var examples = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int pgno = 0; pgno < pages; pgno++)
            {
                bool inOverlay = dirty.Overlay!.TryGet((uint)pgno, out var o);
                PageImage? ov, rc;
                try
                {
                    ov = inOverlay ? o! : dirty.LoadPageForReplay((uint)pgno);
                    rc = recovered.LoadPageForReplay((uint)pgno);
                }
                catch (EseCorruptException ex)
                {
                    unreadable++;
                    if (unreadable <= 5)
                    {
                        Console.WriteLine($"page {pgno}: not comparable: {ex.Message}");
                    }

                    continue;
                }

                if (ov.Nodes.Count == 0 && ov.Dbtime == 0 && rc.Nodes.Count == 0 && rc.Dbtime == 0)
                {
                    continue;
                }

                if (ov!.Opaque)
                {
                    opaque++;
                    continue;
                }

                compared++;
                string? why = LogicalDiff(ov!, rc!);
                if (why is null)
                {
                    continue;
                }

                differ++;
                string category = System.Text.RegularExpressions.Regex.Replace(why, @"0x[0-9A-Fa-f]+|\d+", "#");
                categories[category] = categories.GetValueOrDefault(category) + 1;
                if (!examples.ContainsKey(category))
                {
                    string last = inOverlay ? o!.LastTouch : "(file state, not replayed)";
                    examples[category] = $"page {pgno}: {why}; last touched by: {last}";
                }

                if (shown < 20)
                {
                    shown++;
                    string last = inOverlay ? o!.LastTouch : "(file state, not replayed)";
                    Console.WriteLine($"page {pgno}: {why}; last touched by: {last}");
                }
            }

            Console.WriteLine($"pagediff: {compared} non-empty pages compared, {differ} differ, {unreadable} not comparable, {opaque} opaque space-tree pages skipped; overlay pages {dirty.Overlay!.Count}");
            foreach (var (category, count) in categories.OrderByDescending(kv => kv.Value))
            {
                Console.WriteLine($"  category {count,6} pages: {category}");
                Console.WriteLine($"           first: {examples[category]}");
            }

            return differ == 0 ? 0 : 1;
        }
    }

    /// <summary>Returns the first logical difference between two page images, or null when they agree.</summary>
    internal static string? LogicalDiff(PageImage a, PageImage b)
    {
        const uint maskFlushType = 0x18000; // cpage.hxx: flush type bits, ignored by pagediff
        if (((uint)a.Flags & ~maskFlushType) != ((uint)b.Flags & ~maskFlushType)) return $"flags 0x{(uint)a.Flags:X} vs 0x{(uint)b.Flags:X}";
        if (a.ObjidFdp != b.ObjidFdp) return $"objid {a.ObjidFdp} vs {b.ObjidFdp}";
        if (a.PgnoPrev != b.PgnoPrev || a.PgnoNext != b.PgnoNext) return $"links {a.PgnoPrev}/{a.PgnoNext} vs {b.PgnoPrev}/{b.PgnoNext}";
        if (a.Nodes.Count != b.Nodes.Count) return $"node count {a.Nodes.Count} vs {b.Nodes.Count}";
        for (int i = 0; i < a.Nodes.Count; i++)
        {
            var x = a.Nodes[i];
            var y = b.Nodes[i];
            if (!x.Key.AsSpan().SequenceEqual(y.Key)) return $"node {i} key differs";
            if (!x.Data.AsSpan().SequenceEqual(y.Data)) return $"node {i} data differs ({x.Data.Length} vs {y.Data.Length} bytes)";
            if (((byte)x.Flags & 3) != ((byte)y.Flags & 3)) return $"node {i} flags 0x{(byte)x.Flags:X} vs 0x{(byte)y.Flags:X}";
        }

        return null;
    }

    /// <summary>Checks PageImage.FromBytes/ToBytes round trips for pages [from, to] (read-only; reports mismatches).</summary>
    internal static int RoundTrip(string edbPath, int from, int to)
    {
        using var db = EseDatabase.OpenRawDirty(edbPath);
        int bad = 0, n = 0;
        for (int pgno = from; pgno <= to; pgno++)
        {
            var img = db.LoadPageForReplay((uint)pgno);
            if (img.Nodes.Count == 0 && img.Dbtime == 0)
            {
                continue;
            }

            n++;
            var bytes = img.ToBytes();
            var back = PageImage.FromBytes((uint)pgno, db.CbPage, bytes);
            bool same = back.Dbtime == img.Dbtime && back.Flags == img.Flags && back.ObjidFdp == img.ObjidFdp
                && back.PgnoPrev == img.PgnoPrev && back.PgnoNext == img.PgnoNext && back.Nodes.Count == img.Nodes.Count
                && back.ExternalHeader.AsSpan().SequenceEqual(img.ExternalHeader);
            for (int i = 0; same && i < img.Nodes.Count; i++)
            {
                same = back.Nodes[i].Key.AsSpan().SequenceEqual(img.Nodes[i].Key) && back.Nodes[i].Data.AsSpan().SequenceEqual(img.Nodes[i].Data)
                    && ((byte)back.Nodes[i].Flags & 3) == ((byte)img.Nodes[i].Flags & 3);
            }

            if (!same)
            {
                bad++;
                if (bad <= 5)
                {
                    int di = -1; for (int i = 0; i < img.Nodes.Count; i++) { if (!back.Nodes[i].Key.AsSpan().SequenceEqual(img.Nodes[i].Key) || !back.Nodes[i].Data.AsSpan().SequenceEqual(img.Nodes[i].Data) || ((byte)back.Nodes[i].Flags & 3) != ((byte)img.Nodes[i].Flags & 3)) { di = i; break; } }
                    Console.WriteLine($"page {pgno}: round trip differs (dbtime {img.Dbtime}/{back.Dbtime}, extHdr {img.ExternalHeader.Length}/{back.ExternalHeader.Length}, first node diff {di}: flags {(di >= 0 ? (byte)img.Nodes[di].Flags + "/" + (byte)back.Nodes[di].Flags : "-")}, keylen {(di >= 0 ? img.Nodes[di].Key.Length + "/" + back.Nodes[di].Key.Length : "-")}, datalen {(di >= 0 ? img.Nodes[di].Data.Length + "/" + back.Nodes[di].Data.Length : "-")})");
                }
            }
        }

        Console.WriteLine($"round trip: {n} non-empty pages, {bad} differ");
        return bad == 0 ? 0 : 1;
    }

    /// <summary>Prints one page of the file (header fields, tags, node keys and sizes), read-only.</summary>
    internal static int PageDump(string edbPath, int pgno)
    {
        using var db = EseDatabase.OpenRawDirty(edbPath);
        var img = db.LoadPageForReplay((uint)pgno);
        Console.WriteLine($"page {pgno}: dbtime {img.Dbtime} flags 0x{(uint)img.Flags:X} objid {img.ObjidFdp} prev {img.PgnoPrev} next {img.PgnoNext} ctagReserved {img.CtagReserved} nodes {img.Nodes.Count} extHdr {img.ExternalHeader.Length}");
        for (int i = 0; i < img.Nodes.Count; i++)
        {
            var n = img.Nodes[i];
            Console.WriteLine($"  [{i,3}] flags 0x{(byte)n.Flags:X} key {Convert.ToHexString(n.Key)} data {n.Data.Length}B");
        }

        return 0;
    }

    /// <summary>Prints the replay counters per lrtyp (applied, skipped by dbtime, consumed by macro, unimplemented).</summary>
    internal static void PrintReplay(ReplayStats rs, TextWriter w)
    {
        w.WriteLine("replay: lrtyp  seen  applied  skippedDbtime  consumedByMacro  spaceOnly  preimage  newPageOnly  ignored  unimplemented  undone");
        foreach (var t in rs.Seen.Keys.Union(rs.Applied.Keys).Union(rs.Unimplemented.Keys).Union(rs.Undone.Keys).Order())
        {
            w.WriteLine($"  {(byte)t,4} {rs.Seen.GetValueOrDefault(t),8} {rs.Applied.GetValueOrDefault(t),8} {rs.SkippedDbtime.GetValueOrDefault(t),8} {rs.Consumed.GetValueOrDefault(t),8} {rs.SpaceOnly.GetValueOrDefault(t),8} {rs.PreimageUsed.GetValueOrDefault(t),8} {rs.NewPageOnly.GetValueOrDefault(t),8} {rs.Ignored.GetValueOrDefault(t),7} {rs.Unimplemented.GetValueOrDefault(t),13} {rs.Undone.GetValueOrDefault(t),8}");
        }

        w.WriteLine($"replay: pages changed {rs.PagesChanged}, open sessions (procid, level) {string.Join(" ", rs.OpenSessions)}, open macros {rs.OpenMacros}" + (rs.Error is null ? "" : $", error: {rs.Error}"));
    }
}