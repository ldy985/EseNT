using EseNT.Core.Enums;
using EseNT.Core.Log;

namespace EseNT.Core.Redo;

/// <summary>Per-lrtyp and per-outcome counters of one replay (Phase 2 report).</summary>
public sealed class ReplayStats
{
    /// <summary>Records seen after the redo start, per lrtyp.</summary>
    public SortedDictionary<LrType, long> Seen { get; } = new();

    /// <summary>Records applied to a page, per lrtyp.</summary>
    public SortedDictionary<LrType, long> Applied { get; } = new();

    /// <summary>Records skipped because the page already has dbtime &gt;= dbtimeAfter, per lrtyp.</summary>
    public SortedDictionary<LrType, long> SkippedDbtime { get; } = new();

    /// <summary>Records buffered in a macro and consumed by a split/merge (not applied standalone), per lrtyp.</summary>
    public SortedDictionary<LrType, long> Consumed { get; } = new();

    /// <summary>Space-tree node operations (LRPAGE flags 0x08): dbtime advanced, content not reproduced, per lrtyp.</summary>
    public SortedDictionary<LrType, long> SpaceOnly { get; } = new();

    /// <summary>Split page restored from a page before-image (logrecords.md LRSPLITNEW), per lrtyp.</summary>
    public SortedDictionary<LrType, long> PreimageUsed { get; } = new();

    /// <summary>Split new page rebuilt from the operation alone (split page already past the record), per lrtyp.</summary>
    public SortedDictionary<LrType, long> NewPageOnly { get; } = new();

    /// <summary>Versioned operations undone at end of log or by rollback, per lrtyp (redo.md 15.2).</summary>
    public SortedDictionary<LrType, long> Undone { get; } = new();

    /// <summary>Records with no page effect on logical content, ignored by design (logrecords.md table), per lrtyp.</summary>
    public SortedDictionary<LrType, long> Ignored { get; } = new();

    /// <summary>Records of a type that this engine does not implement (skipped, counted; a correct replay has none).</summary>
    public SortedDictionary<LrType, long> Unimplemented { get; } = new();

    /// <summary>Sessions still at level &gt; 0 at end of log (procid, level).</summary>
    public List<(ushort Procid, byte Level)> OpenSessions { get; } = new();

    /// <summary>Macros still open at end of log (dropped, redo.md 6.3).</summary>
    public int OpenMacros { get; set; }

    /// <summary>Replay error that stopped the redo (only set when partial replay is allowed, pagediff).</summary>
    public string? Error { get; set; }

    /// <summary>Overlay pages after replay.</summary>
    public int PagesChanged { get; set; }

    internal static void Inc(SortedDictionary<LrType, long> d, LrType key, long by = 1) => d[key] = d.GetValueOrDefault(key) + by;
}