namespace EseNT.Core.Schema;

/// <summary>Extended index flags, the high word of the catalog Flags column of an index record (IDXFLAG is a USHORT, src\inc\idb.hxx:66; fIDX*, idb.hxx:71-74).</summary>
[Flags]
public enum IdxFlags : ushort
{
    /// <summary>fIDXExtendedColumns (idb.hxx:71): IDXSEGs are 4-byte JET_COLUMNIDs, not 2-byte FIDs.</summary>
    ExtendedColumns = 0x0001,
    /// <summary>fIDXDotNetGuid (idb.hxx:72).</summary>
    DotNetGuid = 0x0002,
    /// <summary>fIDXDeferredPopulate (idb.hxx:73).</summary>
    DeferredPopulate = 0x0004,
    /// <summary>fIDXOptionallyUnique (idb.hxx:74).</summary>
    OptionallyUnique = 0x0008,
}