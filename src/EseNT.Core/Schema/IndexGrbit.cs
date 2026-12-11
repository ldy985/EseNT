namespace EseNT.Core.Schema;

/// <summary>JET_bitIndex* index grbit (published\inc\jethdr.w:4677-4715).</summary>
[Flags]
public enum IndexGrbit : uint
{
    /// <summary>JET_bitIndexUnique (jethdr.w:4677).</summary>
    Unique = 0x00000001,
    /// <summary>JET_bitIndexPrimary (jethdr.w:4678).</summary>
    Primary = 0x00000002,
    /// <summary>JET_bitIndexDisallowNull (jethdr.w:4679).</summary>
    DisallowNull = 0x00000004,
    /// <summary>JET_bitIndexIgnoreNull (jethdr.w:4680).</summary>
    IgnoreNull = 0x00000008,
    /// <summary>JET_bitIndexClustered40 (jethdr.w:4682).</summary>
    Clustered40 = 0x00000010,
    /// <summary>JET_bitIndexIgnoreAnyNull (jethdr.w:4684).</summary>
    IgnoreAnyNull = 0x00000020,
    /// <summary>JET_bitIndexIgnoreFirstNull (jethdr.w:4685).</summary>
    IgnoreFirstNull = 0x00000040,
    /// <summary>JET_bitIndexLazyFlush (jethdr.w:4686).</summary>
    LazyFlush = 0x00000080,
    /// <summary>JET_bitIndexEmpty (jethdr.w:4687).</summary>
    Empty = 0x00000100,
    /// <summary>JET_bitIndexUnversioned (jethdr.w:4688).</summary>
    Unversioned = 0x00000200,
    /// <summary>JET_bitIndexSortNullsHigh (jethdr.w:4689).</summary>
    SortNullsHigh = 0x00000400,
    /// <summary>JET_bitIndexUnicode (jethdr.w:4690).</summary>
    Unicode = 0x00000800,
    /// <summary>JET_bitIndexTuples (jethdr.w:4692).</summary>
    Tuples = 0x00001000,
    /// <summary>JET_bitIndexTupleLimits (jethdr.w:4695).</summary>
    TupleLimits = 0x00002000,
    /// <summary>JET_bitIndexCrossProduct (jethdr.w:4698).</summary>
    CrossProduct = 0x00004000,
    /// <summary>JET_bitIndexKeyMost (jethdr.w:4699).</summary>
    KeyMost = 0x00008000,
    /// <summary>JET_bitIndexDisallowTruncation (jethdr.w:4700).</summary>
    DisallowTruncation = 0x00010000,
    /// <summary>JET_bitIndexNestedTable (jethdr.w:4701).</summary>
    NestedTable = 0x00020000,
    /// <summary>JET_bitIndexDotNetGuid (jethdr.w:4704).</summary>
    DotNetGuid = 0x00040000,
    /// <summary>JET_bitIndexImmutableStructure (jethdr.w:4707).</summary>
    ImmutableStructure = 0x00080000,
    /// <summary>JET_bitIndexDeferredPopulateCreate (jethdr.w:4711).</summary>
    DeferredPopulateCreate = 0x00100000,
    /// <summary>JET_bitIndexDeferredPopulateProcess (jethdr.w:4712).</summary>
    DeferredPopulateProcess = 0x00200000,
    /// <summary>JET_bitIndexOptionallyUnique (jethdr.w:4715).</summary>
    OptionallyUnique = 0x00400000,
}