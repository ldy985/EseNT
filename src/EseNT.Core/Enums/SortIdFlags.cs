namespace EseNT.Core.Enums;

/// <summary>
/// Flags of a sort id entry in SortDefault.nls (36 bytes: GUID at +0, this dword at +16, compression header index at
/// +20, page tables at +24 and +28, casing offset at +32). kernel32 GetSortTablesInfo copies the dword to the sort node
/// (+0x140); the only bits any function of kernel32 10.0.26100 tests are 0x01, 0x10 and 0x20.
/// </summary>
[Flags]
public enum SortIdFlags : uint
{
    /// <summary>No property.</summary>
    None = 0,

    /// <summary>
    /// Script members 0xC0..0xF9 take three-byte unicode weights: the diacritic weight is the third byte (the Chinese
    /// sorts). Tested by SortGetSortKey, SortGetHashCode, LongCompareString.
    /// </summary>
    ThreeByteWeights = 0x00000001,

    /// <summary>The diacritic run is written in reverse (sort id 00000003, French). Tested by SortGetSortKey, SortCompareString.</summary>
    ReverseDiacritics = 0x00000010,

    /// <summary>
    /// Double compression: a contraction may start at the second of two units with equal weights apart from case (sort
    /// id 00000004, Hungarian). Tested by SortGetSortKey, SortGetHashCode, LongCompareString, FindFirstIndexOfString.
    /// </summary>
    DoubleCompression = 0x00000020,

    /// <summary>
    /// Set for sort ids 00000005 (Latvian) and 00000006. No function of kernel32 or KernelBase 10.0.26100 tests it, so
    /// it changes no sort key; the table does not say what it once selected.
    /// </summary>
    Untested40 = 0x00000040,
}
