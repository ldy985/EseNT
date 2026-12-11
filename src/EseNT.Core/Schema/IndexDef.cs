using EseNT.Core.Enums;
using EseNT.Core.Keys;

namespace EseNT.Core.Schema;

/// <summary>Index definition from the catalog (catalog.md 2.5).</summary>
public sealed class IndexDef
{
    /// <summary>Index name.</summary>
    public required string Name { get; init; }

    /// <summary>Index objid (catalog Id).</summary>
    public required uint Objid { get; init; }

    /// <summary>pgnoFDP of the index tree.</summary>
    public required uint PgnoFdp { get; init; }

    /// <summary>IDB flags (fidb, catalog.md 2.5b).</summary>
    public required IdbFlags Fidb { get; init; }

    /// <summary>fIDXFlags (catalog.md 2.5c).</summary>
    public required IdxFlags FIdx { get; init; }

    /// <summary>cbKeyMost (a USHORT, srcincidb.hxx:190): catalog KeyMost, 255 (JET_cbKeyMost_OLD) when the cell is absent (cat.cxx:4914-4935).</summary>
    public ushort KeyMost { get; init; } = 255;

    /// <summary>
    /// cbVarSegMac (catalog VarSegMac, stored only when it differs from KeyMost; cat.cxx:2846-2850): the most bytes one
    /// variable key segment takes, header included. Equal to <see cref="KeyMost"/> when not stored.
    /// </summary>
    public ushort VarSegMac { get; init; } = 255;

    /// <summary>Locale name of the index's Unicode text segments (catalog LocaleName, for example "en-US"); null when not stored.</summary>
    public string? LocaleName { get; init; }

    /// <summary>LCMapStringEx flags of the index's Unicode text segments (catalog LCMapFlags; the engine's default when not stored).</summary>
    public SortKeyFlags LCMapFlags { get; init; } = SortKeyFlags.EseDefault;

    /// <summary>
    /// NLS version of the sort the index was built with (high half of catalog Version, for example 0x00060502); 0 when not
    /// stored. Sort keys are only reproducible with a weight table of the same version.
    /// </summary>
    public uint NlsVersion { get; init; }

    /// <summary>Defined NLS version (low half of catalog Version); 0 when not stored.</summary>
    public uint DefinedNlsVersion { get; init; }

    /// <summary>The sort id (catalog SortID: the GUID Windows gives the locale's sort); <see cref="Guid.Empty"/> when not stored.</summary>
    public Guid SortId { get; init; }

    /// <summary>True for a tuple (substring) index: the catalog row has TupleLimits.</summary>
    public bool HasTuples { get; init; }

    /// <summary>True for a conditional index (catalog ConditionalColumns): it holds only the rows that meet its condition.</summary>
    public bool IsConditional { get; init; }

    /// <summary>Key segments in order.</summary>
    public required IReadOnlyList<IndexSegment> Segments { get; init; }

    /// <summary>JET grbit mapped from the IDB flags (catalog.md section 3).</summary>
    public IndexGrbit Grbit
    {
        get
        {
            IndexGrbit g = 0;
            Map(Fidb.HasFlag(IdbFlags.Primary), IndexGrbit.Primary);
            Map(Fidb.HasFlag(IdbFlags.Unique), IndexGrbit.Unique);
            Map(FIdx.HasFlag(IdxFlags.DotNetGuid), IndexGrbit.DotNetGuid);
            Map(FIdx.HasFlag(IdxFlags.DeferredPopulate), IndexGrbit.DeferredPopulateCreate);
            Map(Fidb.HasFlag(IdbFlags.NoNullSeg), IndexGrbit.DisallowNull);
            Map(!Fidb.HasFlag(IdbFlags.AllowAllNulls), IndexGrbit.IgnoreNull);
            Map(!Fidb.HasFlag(IdbFlags.AllowFirstNull), IndexGrbit.IgnoreFirstNull);
            Map(!Fidb.HasFlag(IdbFlags.AllowSomeNulls), IndexGrbit.IgnoreAnyNull);
            Map(Fidb.HasFlag(IdbFlags.SortNullsHigh), IndexGrbit.SortNullsHigh);
            Map(Fidb.HasFlag(IdbFlags.CrossProduct), IndexGrbit.CrossProduct);
            Map(Fidb.HasFlag(IdbFlags.DisallowTruncation), IndexGrbit.DisallowTruncation);
            Map(Fidb.HasFlag(IdbFlags.NestedTable), IndexGrbit.NestedTable);

            // JET_bitIndexKeyMost is reported when cbKeyMost > 255 (fcreate.cxx:9693-9696).
            Map(KeyMost > 255, IndexGrbit.KeyMost);
            return g;

            void Map(bool set, IndexGrbit grbit)
            {
                if (set)
                {
                    g |= grbit;
                }
            }
        }
    }
}